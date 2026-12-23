// 商店商品配置读取。content/shop/items.json 是唯一真源；没有内容目录时显式使用内置镜像。
using System;
using System.Collections.Generic;
using System.IO;
using StarPawn.Fleet.Contracts;

namespace StarPawn.Infrastructure
{
    public sealed class JsonShopSource : IShopSource
    {
        private readonly ShopDefinition _definition;

        public JsonShopSource(string contentRoot)
        {
            if (string.IsNullOrEmpty(contentRoot)) throw new ArgumentNullException("contentRoot");
            string path = Path.Combine(contentRoot, "shop", "items.json");
            if (!File.Exists(path))
                throw new FileNotFoundException("找不到商店配置: " + path, path);
            ContentJsonValue root;
            try { root = ContentJsonValue.Parse(File.ReadAllText(path)); }
            catch (Exception ex)
            {
                throw new InvalidOperationException("商店配置解析失败: " + path + " — " + ex.Message, ex);
            }
            _definition = Parse(root, path);
        }

        public ShopDefinition Get() => _definition;

        private static ShopDefinition Parse(ContentJsonValue root, string path)
        {
            if (root.ValueKind != ContentJsonKind.Object)
                throw new FormatException(path + ": 根节点必须是对象");
            var def = new ShopDefinition
            {
                Id = RequireStr(root, "id", path),
                Name = GetStr(root, "name", path)
            };
            ContentJsonValue items;
            if (!root.TryGetProperty("items", out items) || items.ValueKind != ContentJsonKind.Array)
                throw new FormatException(path + ": 缺少 items 数组");
            var list = new List<ShopItemDefinition>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var node in items.EnumerateArray())
            {
                var item = new ShopItemDefinition
                {
                    Id = RequireStr(node, "id", path + ".items"),
                    Name = RequireStr(node, "name", path + ".items"),
                    Description = GetStr(node, "description", path + ".items"),
                    Kind = ParseKind(GetStr(node, "kind", path + ".items")),
                    DefinitionId = GetStr(node, "definitionId", path + ".items"),
                    IconId = GetStr(node, "iconId", path + ".items"),
                    Credits = GetInt(node, "credits", path + ".items"),
                    Alloy = GetInt(node, "alloy", path + ".items")
                };
                if (!ids.Add(item.Id))
                    throw new FormatException(path + ": 商品 id 重复: " + item.Id);
                if (item.Credits < 0 || item.Alloy < 0)
                    throw new FormatException(path + ": " + item.Id + " 的价格不能为负");
                if (item.Kind == ShopItemKind.EscortShip && string.IsNullOrWhiteSpace(item.DefinitionId))
                    throw new FormatException(path + ": " + item.Id + " 缺少 definitionId");
                list.Add(item);
            }
            def.Items = list.ToArray();
            return def;
        }

        private static ShopItemKind ParseKind(string text)
        {
            switch ((text ?? "").Trim().ToLowerInvariant())
            {
                case "":
                case "escort":
                case "escorts":
                case "escortship":
                case "escort_ship": return ShopItemKind.EscortShip;
                default:
                    throw new FormatException("未知商品类型: " + text + "（当前只支持 escortShip）");
            }
        }

        private static string GetStr(ContentJsonValue obj, string key, string where)
        {
            ContentJsonValue v;
            if (!obj.TryGetProperty(key, out v)) return null;
            if (v.ValueKind != ContentJsonKind.String)
                throw new FormatException(where + ": " + key + " 必须是字符串");
            return v.GetString();
        }

        private static string RequireStr(ContentJsonValue obj, string key, string where)
        {
            string value = GetStr(obj, key, where);
            if (string.IsNullOrWhiteSpace(value))
                throw new FormatException(where + ": 缺少字符串字段 " + key);
            return value;
        }

        private static int GetInt(ContentJsonValue obj, string key, string where)
        {
            ContentJsonValue v;
            if (!obj.TryGetProperty(key, out v))
                throw new FormatException(where + ": 缺少整数字段 " + key);
            if (v.ValueKind != ContentJsonKind.Number)
                throw new FormatException(where + ": " + key + " 必须是数字");
            return v.GetInt32();
        }
    }

    /// <summary>没有 content 目录时的内置镜像，数值与 content/shop/items.json 一致。</summary>
    public sealed class BuiltinShopSource : IShopSource
    {
        public ShopDefinition Get()
        {
            return new ShopDefinition
            {
                Id = "shop.items",
                Name = "舰队商店",
                Items = new[]
                {
                    Item("shop.d_destroyer", "D级驱逐舰",
                        "编入护航舰仓库的通用驱逐舰，主炮与副炮均衡，可直接参加战前编成。",
                        "ship.d_destroyer", 300, 60),
                    Item("shop.a_patrol", "A级巡逻舰",
                        "轻型护航舰，造价低、机动性好，适合补充护航编队。",
                        "ship.a_patrol", 150, 30)
                }
            };
        }

        private static ShopItemDefinition Item(string id, string name, string description,
            string definitionId, int credits, int alloy)
        {
            return new ShopItemDefinition
            {
                Id = id,
                Name = name,
                Description = description,
                Kind = ShopItemKind.EscortShip,
                DefinitionId = definitionId,
                IconId = "ship.hull_fill_mask",
                Credits = credits,
                Alloy = alloy
            };
        }
    }
}
