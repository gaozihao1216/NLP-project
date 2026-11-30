// 共用几何工具。
//
// SegmentSphere 原先长在 DamageSystem 里（弹丸扫掠用）。舰-陨石碰撞
// （AsteroidCollisionSystem）与导航避让（NavigationSystem 的路线/预测检测）
// 需要完全相同的「线段 vs 球」数学，于是提取到这里——三个系统共用一份实现，
// 修 bug 或改精度只改一处。

using System;
using StarPawn.Combat.Contracts;

namespace StarPawn.Combat.Domain.Systems
{
    public static class SimGeometry
    {
        /// <summary>
        /// 线段 a→b 与以原点为心、半径 r 的球是否相交，返回最早的进入参数 t∈[0,1]。
        /// 起点已在球内按 t=0 处理。调用方把球心平移到原点（传入相对坐标）。
        /// </summary>
        public static bool SegmentSphere(Vec3 a, Vec3 b, float r, out float t)
        {
            t = 0f;
            Vec3 d = b - a;
            float A = Vec3.Dot(d, d);
            float C = Vec3.Dot(a, a) - r * r;

            if (A < 1e-12f)
            {
                if (C > 0f) return false;
                t = 0f;
                return true;
            }

            float B = 2f * Vec3.Dot(a, d);
            float disc = B * B - 4f * A * C;
            if (disc < 0f) return false;

            float sqrt = (float)Math.Sqrt(disc);
            float t1 = (-B - sqrt) / (2f * A);
            if (t1 >= 0f && t1 <= 1f) { t = t1; return true; }

            float t2 = (-B + sqrt) / (2f * A);
            if (t2 >= 0f && t2 <= 1f) { t = 0f; return true; }   // 起点在球内

            return false;
        }
    }
}
