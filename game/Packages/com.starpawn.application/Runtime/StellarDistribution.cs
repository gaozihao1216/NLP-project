using System;
using StarPawn.Combat.Contracts;
using StarPawn.Foundation;
using StarPawn.Navigation.Contracts;

namespace StarPawn.Application
{
    // 先在局部三维空间采样，再分别投影到星图和战斗天空。与 Unity 和战斗随机流无关。
    public static class StellarDistribution
    {
        public static string Morphology(string id)
        {
            switch (id)
            {
                case "sys.kaila": return "双臂旋涡";
                case "sys.zhongzhou": return "棒旋星系";
                case "sys.luoxia": return "倾斜椭球";
                case "sys.huiyu": return "双核星团";
                case "sys.beicang": return "环状星系";
                case "sys.luanliu": return "不规则星流";
                default: return "球状星团";
            }
        }

        public static float Radius(StarMapDefinition map, StarMapNodeDefinition node) => map.ClusterRadius(node);

        public static StellarBody[] Catalog(int seed, StarMapNodeDefinition node, float radius) =>
            StellarCatalog.Generate(seed, node.SystemId, radius, node.PrimaryStar);

        public static StellarPoint[] Generate(int seed, StarMapNodeDefinition node, float radius) =>
            Array.ConvertAll(Catalog(seed, node, radius), star => new StellarPoint(star));

        public static BattleStar[] ForBattle(StarMapDefinition map, string systemId)
        {
            if (map?.Nodes == null) return Array.Empty<BattleStar>();
            var node = Array.Find(map.Nodes, n => n != null && n.SystemId == systemId);
            if (node == null) return Array.Empty<BattleStar>();
            var stars = Array.ConvertAll(Catalog(map.WorldSeed, node, Radius(map, node)), star => new BattleStar(star));
            // 旧星图只有标量光照，其程序星点仍只作背景。
            if (node.PrimaryStar == null)
                for (int i = 0; i < stars.Length; i++)
                    stars[i] = new BattleStar(stars[i].OffsetKm, stars[i].Brightness, stars[i].Warmth);
            return stars;
        }
    }
}
