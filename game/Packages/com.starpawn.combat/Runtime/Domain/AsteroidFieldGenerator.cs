// 地形生成版本 2：沿敌我部署方向生成四个陨石簇，使用独立确定性随机序列。
using System;
using StarPawn.Combat.Contracts;
using StarPawn.Foundation;

namespace StarPawn.Combat.Domain
{
    public static class AsteroidFieldGenerator
    {
        public const float SurfaceGapKm = 4f;

        public static void Generate(CombatWorld world, BattleStartSpec spec)
        {
            if (spec.Obstacles != null)
            {
                foreach (var placed in spec.Obstacles)
                {
                    float hull = Obstacle.HullForRadius(placed.RadiusKm);
                    world.Rocks.Add(new Obstacle
                    {
                        Id = placed.Id, Pos = placed.PositionKm, RadiusKm = placed.RadiusKm,
                        InitialHull = hull, Hull = hull
                    });
                }
                return;
            }
            if (spec.AsteroidCount == 0 || string.IsNullOrEmpty(spec.BattlefieldLayout) ||
                spec.BattlefieldLayout.IndexOf("asteroid", StringComparison.OrdinalIgnoreCase) < 0) return;

            Vec3 start = Center(spec.Allies);
            Vec3 end = Center(spec.Enemies);
            Vec3 delta = end - start;
            float distance = delta.Length;
            Vec3 forward = distance > 1e-4f ? delta.Normalized : new Vec3(0f, 0f, 1f);
            float span = Math.Max(400f, distance);
            Vec3 referenceUp = Math.Abs(Vec3.Dot(forward, Vec3.Up)) > 0.95f
                ? new Vec3(1f, 0f, 0f) : Vec3.Up;
            Vec3 right = Vec3.Cross(referenceUp, forward).Normalized;
            Vec3 up = Vec3.Cross(forward, right).Normalized;
            float corridorRadius = Math.Max(12f, distance * 0.015f);
            float spawnClearance = Math.Max(25f, distance * 0.03f);
            var random = new DeterministicRandom(unchecked(spec.RandomSeed ^ 0x53A91D27));

            // 中心分段错开并交替位于两侧，四簇不会集中堆在同一交战端。
            var centers = new Vec3[4];
            for (int i = 0; i < centers.Length; i++)
            {
                float along = (0.2f + i * 0.2f) * span;
                float lateral = (i % 2 == 0 ? -1f : 1f) * span *
                    (0.09f + random.NextFloat() * 0.04f);
                float height = (random.NextFloat() - 0.5f) * span * 0.06f;
                centers[i] = start + forward * along + right * lateral + up * height;
            }

            for (int i = 0; i < spec.AsteroidCount; i++)
            {
                // 有限重试。安全约束优先，无法放置时保留较少的实际数量。
                for (int attempt = 0; attempt < 100; attempt++)
                {
                    float radius = random.NextFloat() < 0.15f
                        ? 6f + random.NextFloat() * 4f : 1f + random.NextFloat() * 3f;
                    Vec3 pos = centers[i % centers.Length] +
                        forward * (Gaussian(random) * span * 0.035f) +
                        right * (Gaussian(random) * span * 0.025f) +
                        up * (Gaussian(random) * span * 0.015f);
                    if (!CanPlace(world, pos, radius, start, end, corridorRadius, spawnClearance)) continue;

                    float hull = Obstacle.HullForRadius(radius);
                    world.Rocks.Add(new Obstacle
                    {
                        Id = new EntityId(world.NextObstacleId()), Pos = pos,
                        RadiusKm = radius, InitialHull = hull, Hull = hull
                    });
                    break;
                }
            }
        }

        private static Vec3 Center(FleetEntry[] entries)
        {
            Vec3 sum = Vec3.Zero;
            int count = 0;
            foreach (var entry in entries)
            {
                if (!entry.IsLaunchable) continue;
                sum += new Vec3(entry.Spawn.X, entry.Spawn.Y, entry.Spawn.Z);
                count++;
            }
            return count > 0 ? sum * (1f / count) : Vec3.Zero;
        }

        // Box-Muller 高斯采样，拒绝超过两倍标准差的尾部，最多尝试 16 次。
        private static float Gaussian(DeterministicRandom random)
        {
            for (int i = 0; i < 16; i++)
            {
                double u = Math.Max(1e-7, random.NextFloat());
                double value = Math.Sqrt(-2.0 * Math.Log(u)) *
                    Math.Cos(2.0 * Math.PI * random.NextFloat());
                if (Math.Abs(value) <= 2.0) return (float)value;
            }
            return 0f;
        }

        private static bool CanPlace(CombatWorld world, Vec3 pos, float radius,
            Vec3 start, Vec3 end, float corridor, float spawnClearance)
        {
            Vec3 axis = end - start;
            float t = axis.SqrLength > 1e-6f
                ? Math.Max(0f, Math.Min(1f, Vec3.Dot(pos - start, axis) / axis.SqrLength)) : 0f;
            if (Vec3.Distance(pos, start + axis * t) < corridor + radius) return false;
            foreach (var ship in world.Ships)
            {
                float safety = Math.Max(ship.Stats.ShieldRadiusKm, ship.RadiusKm);
                if (Vec3.Distance(pos, ship.Pos) < spawnClearance + radius + safety) return false;
            }
            foreach (var rock in world.Rocks)
                if (Vec3.Distance(pos, rock.Pos) < radius + rock.RadiusKm + SurfaceGapKm) return false;
            return true;
        }
    }
}
