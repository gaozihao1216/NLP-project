using System;

namespace StarPawn.Foundation
{
    // 关卡加载器和战役门面共用同一份采样逻辑。生成参数不消耗额外随机数，原星点位置保持不变。
    public static class StellarCatalog
    {
        public static float Radius(float x, float z, System.Collections.Generic.IEnumerable<(float x, float z)> centers)
        {
            double nearest = double.PositiveInfinity;
            foreach (var center in centers)
            {
                double dx = center.x - x, dz = center.z - z;
                double d = dx * dx + dz * dz;
                if (d > 0) nearest = Math.Min(nearest, d);
            }
            return double.IsInfinity(nearest) ? 8f : (float)Math.Sqrt(nearest) * 0.48f;
        }

        private static StellarBody Create(string system, int slot, float x, float y, float z, float brightness, float warmth)
        {
            // 每个星系的典型恒星族群（K、km），不由战场距离反推单颗恒星的光度。
            double baseK, baseKm;
            switch (system)
            {
                case "sys.kaila": baseK = 4300; baseKm = 245910; break;
                case "sys.zhongzhou": baseK = 3000; baseKm = 70492; break;
                case "sys.luoxia": baseK = 3700; baseKm = 180250; break;
                case "sys.huiyu": baseK = 3050; baseKm = 119350; break;
                case "sys.beicang": baseK = 5100; baseKm = 484720; break;
                case "sys.luanliu": baseK = 4060; baseKm = 257350; break;
                default: baseK = 4000; baseKm = 240000; break;
            }
            double temperature = Math.Max(2400, Math.Round(baseK * (1 + 0.35 * (0.5 - warmth) + 0.12 * (brightness - 0.625))));
            double radius = baseKm * (0.60 + 0.65 * brightness);
            string spectral = temperature < 3700 ? "MV" : temperature < 5200 ? "KV" : temperature < 6000 ? "GV" : "FV";
            string code = (slot + 1).ToString("D3", System.Globalization.CultureInfo.InvariantCulture);
            string key = system.StartsWith("sys.", StringComparison.Ordinal) ? system.Substring(4) : system;
            return new StellarBody("star." + key + "." + code, system, code, spectral, slot,
                radius, temperature, x, y, z, brightness, warmth);
        }

        public static StellarBody[] Generate(int seed, string systemId, float radius, PrimaryStar primary)
        {
            if (string.IsNullOrEmpty(systemId) || radius <= 0) return Array.Empty<StellarBody>();
            foreach (char c in systemId) seed = unchecked(seed * 31 + c);
            var rng = new DeterministicRandom(seed);
            double U() => rng.NextFloat();
            double Normal() => Math.Sqrt(-2 * Math.Log(Math.Max(1e-9, U()))) * Math.Cos(2 * Math.PI * U());
            var stars = new StellarBody[rng.NextInt(64, 113)];
            for (int i = 0; i < stars.Length; i++)
            {
                double x, y, z, warmth, r, angle;
                // 对称双臂和双核交替取样，避免小样本下某一侧缺失。
                int side = i % 2 == 0 ? 1 : -1;
                do
                {
                    switch (systemId)
                    {
                        case "sys.kaila":
                            r = 0.09 + 0.84 * U();
                            angle = 4.9 * r + 0.13 * Normal();
                            x = side * r * Math.Cos(angle);
                            z = side * r * Math.Sin(angle);
                            y = 0.065 * Normal() + 0.16 * z;
                            warmth = 0.96 - r;
                            break;
                        case "sys.zhongzhou":
                            // 细长中央棒的两端各伸出一条短弯臂。
                            double t = U();
                            angle = 2.55 * t;
                            x = side * (i % 4 < 2 ? t * 0.48 : 0.48 + 0.35 * Math.Sin(angle));
                            z = (i % 4 < 2 ? 0 : side * 0.32 * (1 - Math.Cos(angle))) + 0.046 * Normal();
                            y = 0.075 * Normal() - 0.24 * x;
                            warmth = 0.42;
                            break;
                        case "sys.luoxia":
                            double major = 0.46 * Normal(), minor = 0.16 * Normal();
                            x = 0.8 * major - 0.6 * minor;
                            z = 0.6 * major + 0.8 * minor;
                            y = 0.21 * Normal();
                            warmth = 0.86;
                            break;
                        case "sys.huiyu":
                            x = side * 0.39 + 0.16 * Normal();
                            z = -side * 0.23 + 0.14 * Normal();
                            y = side * 0.18 + 0.11 * Normal();
                            warmth = side > 0 ? 0.90 : 0.12;
                            break;
                        case "sys.beicang":
                            angle = 2 * Math.PI * (i + U()) / stars.Length;
                            r = 0.65 + 0.055 * Normal();
                            x = r * Math.Cos(angle);
                            z = r * Math.Sin(angle);
                            y = 0.32 * z + 0.055 * Normal();
                            warmth = 0.09;
                            break;
                        case "sys.luanliu":
                            // 三个疏密不同的团块，沿弯曲的潮汐尾拉开。
                            double knot = i % 5 < 2 ? -0.55 : i % 5 < 4 ? 0.05 : 0.58;
                            x = knot + 0.16 * Normal();
                            z = 0.32 * Math.Sin(5.5 * x + 0.4) + 0.12 * Normal();
                            y = 0.24 * Math.Cos(4 * x) + 0.12 * Normal();
                            warmth = U();
                            break;
                        default:
                            x = 0.35 * Normal(); y = 0.35 * Normal(); z = 0.35 * Normal();
                            warmth = 0.5;
                            break;
                    }
                } while (x * x + y * y + z * z > 1);
                stars[i] = Create(systemId, i, (float)x * radius, (float)y * radius, (float)z * radius,
                    (float)(0.25 + 0.75 * U()), (float)Math.Max(0, Math.Min(1, warmth + 0.09 * Normal())));
            }
            // 先完整采样再替换固定槽位，避免改变其余星点的随机序列。

            if (primary != null)
            {
                if (primary.SystemId.ToString() != systemId || primary.Slot >= stars.Length)
                    throw new FormatException(systemId + " 主星归属或槽位无效");
                stars[primary.Slot] = primary;
            }
            return stars;
        }

    }

    // 只在创建星图快照或启动战斗时选择一次。按距离取样，按辐照度分配光照。
    public sealed class StellarLighting
    {
        public const int MaxSources = 3;
        public readonly System.Collections.Generic.IReadOnlyList<StellarBody> Sources;
        public readonly double IrradianceWm2;
        public readonly float Light01;
        public static readonly StellarLighting Empty = new StellarLighting(Array.Empty<StellarBody>());

        public StellarLighting(StellarBody[] catalog)
        {
            var sorted = (StellarBody[])catalog.Clone();
            Array.Sort(sorted, (a, b) =>
            {
                int order = a.DistanceKm.CompareTo(b.DistanceKm);
                return order != 0 ? order : string.CompareOrdinal(a.Id.ToString(), b.Id.ToString());
            });
            if (sorted.Length > MaxSources) Array.Resize(ref sorted, MaxSources);
            Sources = Array.AsReadOnly(sorted);
            foreach (var star in sorted) IrradianceWm2 += star.IrradianceWm2;
            Light01 = StellarBody.NormalizeIrradiance(IrradianceWm2);
        }

        public float Weight(int i) => (float)(Sources[i].IrradianceWm2 / IrradianceWm2);
        public bool Includes(int slot)
        {
            for (int i = 0; i < Sources.Count; i++) if (Sources[i].Slot == slot) return true;
            return false;
        }
    }
}
