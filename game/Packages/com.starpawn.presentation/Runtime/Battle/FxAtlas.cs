// 瞬时特效贴图图集：全部运行时程序化生成，不依赖任何美术资产。
//
// 图集 4×3 格、每格 128px（512×384），白色 + alpha 遮罩，颜色由顶点色乘上去。
// 每个单元四周 3px 强制透明，双线性采样不会串到相邻单元。
// 只给 BattleFx 用（internal）；改形状/数量时同步 FxTex 与 BattleFx 里的 Tex 索引。

using UnityEngine;

namespace StarPawn.Presentation
{
    public enum FxTex : byte
    {
        Glow = 0,   // 柔光圆盘
        Core = 1,   // 亮核（中心极亮、衰减快）
        Ring = 2,   // 细环（冲击环 / 护盾涟漪）
        Star = 3,   // 星芒（炮口焰）
        Streak = 4, // 拖尾（横向拉长的彗尾）
        Beam = 5,   // 光束带（横向渐变、两端收口）
        Puff = 6,   // 烟团（余烬 / 残烟）
        Hex = 7,    // 六边形网格（护盾）
        Plume = 8   // 引擎锥焰（u=1 端在喷口最宽最亮，向尾端收细变暗）
    }

    internal static class FxAtlas
    {
        public const int Cols = 4;
        public const int Rows = 3;
        public const int Cell = 128;
        public const int Width = Cols * Cell;
        public const int Height = Rows * Cell;

        public static Texture2D Build()
        {
            Texture2D tex = new Texture2D(Width, Height, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[Width * Height];

            for (int cell = 0; cell < Cols * Rows; cell++)
            {
                int ox = (cell % Cols) * Cell;
                int oy = (cell / Cols) * Cell;
                FxTex kind = (FxTex)cell;
                for (int y = 0; y < Cell; y++)
                {
                    for (int x = 0; x < Cell; x++)
                    {
                        float u = (x + 0.5f) / Cell * 2f - 1f;
                        float v = (y + 0.5f) / Cell * 2f - 1f;
                        float a = Shade(kind, u, v);

                        int edge = Mathf.Min(Mathf.Min(x, Cell - 1 - x), Mathf.Min(y, Cell - 1 - y));
                        if (edge < 3) a *= edge / 3f;

                        byte b = (byte)Mathf.RoundToInt(Mathf.Clamp01(a) * 255f);
                        px[(oy + y) * Width + (ox + x)] = new Color32(255, 255, 255, b);
                    }
                }
            }

            tex.SetPixels32(px);
            tex.Apply();
            return tex;
        }

        /// <summary>取某格在图集里的 uv 范围（向内缩半个纹素）。</summary>
        public static void Rect(int tex, out float u0, out float v0, out float u1, out float v1)
        {
            int col = tex % Cols;
            int row = tex / Cols;
            u0 = (col * Cell + 0.5f) / Width;
            u1 = ((col + 1) * Cell - 0.5f) / Width;
            v0 = (row * Cell + 0.5f) / Height;
            v1 = ((row + 1) * Cell - 0.5f) / Height;
        }

        private static float Shade(FxTex kind, float u, float v)
        {
            float r = Mathf.Sqrt(u * u + v * v);
            float ax = Mathf.Abs(u);
            float ay = Mathf.Abs(v);

            switch (kind)
            {
                case FxTex.Glow:
                    return Pow(Sat(1f - r), 2.2f);

                case FxTex.Core:
                    return Pow(Sat(1f - r * 1.45f), 3.2f) + 0.4f * Pow(Sat(1f - r), 2.4f);

                case FxTex.Ring:
                {
                    float d = (r - 0.72f) / 0.085f;
                    return (float)System.Math.Exp(-d * d) + 0.22f * Pow(Sat(1f - r), 3f);
                }

                case FxTex.Star:
                {
                    float core = Pow(Sat(1f - r * 1.8f), 3f);
                    float sp1 = Pow(Sat(1f - ay * 18f), 2.4f) * Pow(Sat(1f - ax), 1.4f);
                    float sp2 = Pow(Sat(1f - ax * 18f), 2.4f) * Pow(Sat(1f - ay), 1.4f);
                    float du = (u + v) * 0.70710678f;
                    float dv = (u - v) * 0.70710678f;
                    float adx = Mathf.Abs(du);
                    float ady = Mathf.Abs(dv);
                    float sp3 = Pow(Sat(1f - ady * 26f), 2.4f) * Pow(Sat(1f - adx), 2f) * 0.5f;
                    float sp4 = Pow(Sat(1f - adx * 26f), 2.4f) * Pow(Sat(1f - ady), 2f) * 0.5f;
                    return core + sp1 + sp2 + sp3 + sp4;
                }

                case FxTex.Streak:
                {
                    float body = Pow(Sat(1f - ay * 2.1f), 2.2f) * Pow(Sat(1f - ax), 1.15f);
                    float hot = 0.7f * Pow(Sat(1f - ay * 8f), 2f) * Sat(1f - ax);
                    return body + hot;
                }

                case FxTex.Beam:
                {
                    // u 在 [-1,1]：换成 0..1 后做两端收口（先收成 0..1，否则左右不对称）。
                    float u01 = u * 0.5f + 0.5f;
                    float across = Pow(Sat(1f - ay), 1.7f);
                    float ends = Sat(u01 * 16f) * Sat((1f - u01) * 16f);
                    float hot = 0.8f * Pow(Sat(1f - ay * 3.2f), 2f);
                    return (across + hot) * (0.25f + 0.75f * ends);
                }

                case FxTex.Puff:
                {
                    float blob = Pow(Sat(1f - r * 0.92f), 1.5f);
                    float n = 0.58f
                        + 0.22f * Mathf.Sin(u * 4.9f + 0.6f) * Mathf.Sin(v * 4.3f + 2.1f)
                        + 0.16f * Mathf.Sin((u * 2.9f + v * 3.4f) * 2.4f + 1.7f)
                        + 0.10f * Mathf.Sin((u * -3.1f + v * 2.6f) * 3.1f + 0.4f);
                    return blob * Sat(n);
                }

                case FxTex.Hex:
                    return HexShade(u, v, r);

                case FxTex.Plume:
                    return PlumeShade(u, v);

                default:
                    return 0f;
            }
        }

        // 引擎锥焰：u=1 端（u01=1）是喷口——最宽最亮，向尾端（u01=0）收细变暗。
        private static float PlumeShade(float u, float v)
        {
            float u01 = u * 0.5f + 0.5f;
            float ay = Mathf.Abs(v);
            float w = 0.10f + 0.62f * Pow(u01, 1.15f);          // v 单位下的半宽
            float across = Sat(1f - ay / w);
            float tailFade = Sat(u01 * 9f);
            float body = Pow(across, 1.9f) * Pow(u01, 1.4f) * tailFade;
            float hot = 0.85f * Pow(Sat(1f - ay / (w * 0.42f)), 1.8f) * Pow(u01, 2.2f) * tailFade;
            return body * 0.85f + hot;
        }

        // 点顶六边形网格线，叠径向衰减：护盾局部受击贴片。
        private static float HexShade(float u, float v, float r)
        {
            const float s = 0.62f;
            float px = (u + 1f) * 3.2f;
            float py = (v + 1f) * 3.2f;
            int row = Mathf.FloorToInt(py / (1.5f * s));
            float xOff = (row & 1) != 0 ? 0.5f : 0f;
            int col = Mathf.FloorToInt(px / (1.7320508f * s) - xOff);
            float cx = (col + 0.5f + xOff) * (1.7320508f * s);
            float cy = (row + 0.5f) * (1.5f * s);
            float lx = Mathf.Abs(px - cx);
            float ly = Mathf.Abs(py - cy);
            float hd = Mathf.Max(lx, lx * 0.5f + ly * 0.8660254f);
            float line = Sat((hd - s * 0.84f) / (s * 0.12f));
            float fill = 0.10f + 0.90f * line;
            return fill * Pow(Sat(1f - r), 0.85f);
        }

        private static float Sat(float x) => x < 0f ? 0f : (x > 1f ? 1f : x);
        private static float Pow(float a, float p) => Mathf.Pow(a, p);
    }
}
