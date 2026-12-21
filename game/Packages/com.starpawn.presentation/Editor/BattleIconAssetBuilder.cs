// Editor 菜单：从 Art/UI/Skills/icon-map.json 生成 Resources/Battle/IconAssets.asset。
//
// icon-map.json 给出 21 个语义 ID -> PNG 文件。所有 PNG 已在 Art/UI/Skills/ 下有 .meta。
// 单色剪影（colored=false）Solid/Outline/Ghost 共用同一张白 alpha 图，由 GUI.color 染色；
// 彩色徽标（colored=true）同理（不可染色，三态共用彩色图）。
// FillMask 统一用 ship_hull_fill_mask.png（HUD 舰体填充遮罩）。

using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace StarPawn.Presentation.Editor
{
    public static class BattleIconAssetBuilder
    {
        private const string MapPath = "Assets/Game/Art/UI/Skills/icon-map.json";
        private const string AssetPath = "Assets/Game/Resources/Battle/IconAssets.asset";
        private const string FillMaskPath = "Assets/Game/Art/UI/Skills/ship_hull_fill_mask.png";

        [Serializable]
        private class IconMapEntry
        {
            public string id;
            public string file;
            public bool colored;
        }

        [Serializable]
        private class IconMap
        {
            public IconMapEntry[] icons;
        }

        [MenuItem("StarPawn/重建图标资产")]
        public static void Rebuild()
        {
            if (!File.Exists(MapPath))
            {
                Debug.LogError("[StarPawn] 找不到 " + MapPath);
                return;
            }

            IconMap map;
            try { map = JsonUtility.FromJson<IconMap>(File.ReadAllText(MapPath)); }
            catch (Exception e)
            {
                Debug.LogError("[StarPawn] 解析 icon-map.json 失败: " + e.Message);
                return;
            }
            if (map == null || map.icons == null || map.icons.Length == 0)
            {
                Debug.LogError("[StarPawn] icon-map.json 没有图标条目");
                return;
            }

            Texture2D fillMask = AssetDatabase.LoadAssetAtPath<Texture2D>(FillMaskPath);
            var assets = new List<BattleIconAsset>(map.icons.Length);
            int missing = 0;
            foreach (var entry in map.icons)
            {
                if (entry == null || string.IsNullOrEmpty(entry.id) || string.IsNullOrEmpty(entry.file)) continue;
                string path = "Assets/Game/Art/UI/Skills/" + entry.file.Replace('\\', '/');
                Texture2D tex = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
                if (tex == null)
                {
                    Debug.LogWarning("[StarPawn] 图标 PNG 缺失: " + path);
                    missing++;
                    continue;
                }
                assets.Add(new BattleIconAsset
                {
                    Id = entry.id,
                    Solid = tex,
                    Outline = tex,
                    Ghost = tex,
                    FillMask = fillMask != null ? fillMask : tex
                });
            }

            BattleIconSet set = AssetDatabase.LoadAssetAtPath<BattleIconSet>(AssetPath);
            if (set == null)
            {
                set = ScriptableObject.CreateInstance<BattleIconSet>();
                string dir = Path.GetDirectoryName(AssetPath);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                AssetDatabase.CreateAsset(set, AssetPath);
            }
            set.Icons = assets.ToArray();
            EditorUtility.SetDirty(set);
            AssetDatabase.SaveAssets();
            Debug.Log("[StarPawn] 图标资产已重建: " + AssetPath + "（" + assets.Count + " 个，缺失 " + missing + "）");
        }
    }
}
