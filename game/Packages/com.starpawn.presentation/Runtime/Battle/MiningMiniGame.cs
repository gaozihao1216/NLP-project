// 资源采集页的 2D 体素矿洞小游戏状态机（纯 C#，不依赖 Unity）。
// 表现层只负责把 _cells / Ores / Beetles / Explosions 画成色块，并把 WASD、鼠标朝向和左键点击送进来。
// 挖到一块矿时通过 OnOreMined 通知外层，由门面真正入账。
using System;
using System.Collections.Generic;

namespace StarPawn.Presentation
{
    public sealed class MiningMiniGame
    {
        public enum CellType { Empty, Rock, Ore }

        public sealed class OreNode
        {
            public int X;
            public int Y;
            public float Progress;
        }

        public sealed class Beetle
        {
            public float X;
            public float Y;
            public float Phase;
            public float HomeX;
            public float HomeY;
            public float TargetX;
            public float TargetY;
            public float WanderDecision;
            public bool Chasing;
        }

        public sealed class Explosion
        {
            public float X;
            public float Y;
            public float Age;
        }

        public const int Width = 160;
        public const int Height = 100;
        public const int MaxHealth = 3;
        public const int InitialOreCount = 24;

        public const float SwingDuration = 0.22f;
        public const float AttackRange = 2.4f;
        /// <summary>剑气扇形的总张角（度）：前方 ±AttackArcDegrees/2。</summary>
        public const float AttackArcDegrees = 60f;
        private static readonly float AttackHalfArcCos = (float)Math.Cos(AttackArcDegrees * 0.5f * Math.PI / 180.0);
        public const float PlayerRadius = 0.3f;
        public const float BeetleRadius = 0.25f;

        public const float BeetleChaseRange = 7f;
        public const float BeetleLoseRange = 9f;
        public const float BeetleExplosionRadius = 0.68f;
        public const float BeetleWanderSpeed = 0.85f;
        public const float BeetleChaseSpeed = 1.9f;
        public const float BeetleWanderRadius = 2.2f;
        public const float ExplosionDuration = 0.38f;
        public const int MaxBeetles = 40;

        public const float BaseSpawnInterval = 2.5f;
        public const float MinSpawnInterval = 0.3f;
        public const float SpawnRamp = 0.15f;
        public const float BeetleSpawnNearMin = 8f;
        public const float BeetleSpawnNearMax = 10f;

        private readonly CellType[,] _cells = new CellType[Width, Height];
        private readonly List<OreNode> _ores = new List<OreNode>();
        private readonly List<Beetle> _beetles = new List<Beetle>();
        private readonly List<Explosion> _explosions = new List<Explosion>();
        private Random _random;
        private int _seed;
        private int _startX;
        private int _startY;
        private float _spawnTimer;
        private float _hurtFlash;
        private float _swingTime;
        private float _elapsed;

        public float PlayerX { get; private set; }
        public float PlayerY { get; private set; }
        public float FacingX { get; private set; } = 1f;
        public float FacingY { get; private set; }
        public float MineRadius = 2.2f * 0.75f;
        public float MoveSpeed = 5.5f;
        public int OreMined { get; private set; }
        public int BeetlesKilled { get; private set; }
        public int BeetlesExploded { get; private set; }
        public int Health { get; private set; } = MaxHealth;
        public bool GameOver => Health <= 0;
        public bool IsSwinging => _swingTime > 0f;
        public float SwingProgress => _swingTime > 0f ? 1f - _swingTime / SwingDuration : 0f;
        public float HurtFlash => _hurtFlash > 0f ? _hurtFlash : 0f;
        public float ElapsedTime => _elapsed;
        public float CurrentSpawnInterval => SpawnIntervalAt(_elapsed);
        public IReadOnlyList<OreNode> Ores => _ores;
        public IReadOnlyList<Beetle> Beetles => _beetles;
        public IReadOnlyList<Explosion> Explosions => _explosions;

        public event Action OnOreMined;
        public event Action OnPlayerHurt;
        public event Action OnBeetleKilled;

        public MiningMiniGame(int seed = 20261218)
        {
            Reset(seed);
        }

        /// <summary>刷新间隔随时间线性缩短，下限 MinSpawnInterval。</summary>
        public static float SpawnIntervalAt(float elapsed)
        {
            if (elapsed < 0f) elapsed = 0f;
            float interval = BaseSpawnInterval / (1f + elapsed * SpawnRamp);
            return interval < MinSpawnInterval ? MinSpawnInterval : interval;
        }

        public void Reset(int seed)
        {
            _seed = seed;
            _random = new Random(unchecked(seed * 7919 + 17));

            for (int x = 0; x < Width; x++)
                for (int y = 0; y < Height; y++)
                    _cells[x, y] = CellType.Rock;

            GenerateCaves();

            _ores.Clear();
            _beetles.Clear();
            _explosions.Clear();

            PlayerX = _startX + 0.5f;
            PlayerY = _startY + 0.5f;
            FacingX = 1f;
            FacingY = 0f;

            _spawnTimer = BaseSpawnInterval;
            _hurtFlash = 0f;
            _swingTime = 0f;
            _elapsed = 0f;
            OreMined = 0;
            BeetlesKilled = 0;
            BeetlesExploded = 0;
            Health = MaxHealth;

            for (int i = 0; i < InitialOreCount; i++) SpawnOre();
        }

        public CellType CellAt(int x, int y)
        {
            if (x < 0 || y < 0 || x >= Width || y >= Height) return CellType.Rock;
            return _cells[x, y];
        }

        /// <summary>测试与演示用：直接把机器人放到指定世界坐标，不做碰撞校验。</summary>
        public void PlacePlayer(float x, float y)
        {
            PlayerX = x;
            PlayerY = y;
        }

        /// <summary>测试与演示用：在指定世界坐标生成一只甲虫。</summary>
        public void SpawnBeetleAt(float x, float y)
        {
            AddBeetle(x, y);
        }

        /// <summary>
        /// 推进一帧。moveX/moveY 是 -1..1 的方向；aimX/aimY 是从玩家指向鼠标的世界方向；
        /// attack 为本帧是否按下左键（无冷却，每次按下立即挥砍一次）。
        /// </summary>
        public void Step(float dt, float moveX, float moveY, float aimX, float aimY, bool attack)
        {
            if (dt <= 0f || GameOver) return;
            if (dt > 0.1f) dt = 0.1f;

            _elapsed += dt;

            float aimLen = (float)Math.Sqrt(aimX * aimX + aimY * aimY);
            if (aimLen > 0.0001f)
            {
                FacingX = aimX / aimLen;
                FacingY = aimY / aimLen;
            }

            if (_hurtFlash > 0f) _hurtFlash -= dt;
            if (_swingTime > 0f) _swingTime -= dt;
            if (attack) Attack();

            Move(moveX, moveY, dt);
            UpdateBeetles(dt);
            UpdateExplosions(dt);
            if (!GameOver) UpdateMining(dt);
        }

        // ---- 洞穴生成：若干连通洞室 + 走廊，全部与出生洞室连通 ----

        private void GenerateCaves()
        {
            // 中心出生洞室 + 周围 6 个洞室，坐标按比例分布并加入随机抖动。
            float[,] layout =
            {
                { 0.50f, 0.50f },
                { 0.18f, 0.22f },
                { 0.82f, 0.22f },
                { 0.18f, 0.78f },
                { 0.82f, 0.78f },
                { 0.50f, 0.13f },
                { 0.50f, 0.87f }
            };
            int count = layout.GetLength(0);
            int[] cx = new int[count];
            int[] cy = new int[count];

            for (int i = 0; i < count; i++)
            {
                cx[i] = (int)Math.Round(layout[i, 0] * Width) + _random.Next(-4, 5);
                cy[i] = (int)Math.Round(layout[i, 1] * Height) + _random.Next(-4, 5);
                cx[i] = ClampInt(cx[i], 14, Width - 15);
                cy[i] = ClampInt(cy[i], 12, Height - 13);

                int rx = (i == 0 ? 10 : 7) + _random.Next(-2, 3);
                int ry = (i == 0 ? 8 : 6) + _random.Next(-2, 3);
                if (rx < 5) rx = 5;
                if (ry < 4) ry = 4;
                CarveChamber(cx[i], cy[i], rx, ry, i);
            }

            for (int i = 1; i < count; i++)
                CarveCorridor(cx[0], cy[0], cx[i], cy[i], (i & 1) == 0);

            _startX = cx[0];
            _startY = cy[0];
            // 出生点再保证一小块空地。
            for (int y = _startY - 1; y <= _startY + 1; y++)
                for (int x = _startX - 1; x <= _startX + 1; x++)
                    if (InCarveBounds(x, y)) _cells[x, y] = CellType.Empty;
        }

        private void CarveChamber(int cx, int cy, int rx, int ry, int salt)
        {
            for (int y = cy - ry - 1; y <= cy + ry + 1; y++)
            {
                for (int x = cx - rx - 1; x <= cx + rx + 1; x++)
                {
                    if (!InCarveBounds(x, y)) continue;
                    float nx = (x - cx) / (float)rx;
                    float ny = (y - cy) / (float)ry;
                    float d = nx * nx + ny * ny;
                    if (d <= 0.85f)
                        _cells[x, y] = CellType.Empty;
                    else if (d <= 1f && Noise(x, y, _seed ^ (salt * 7919 + 13)) > 0.3f)
                        _cells[x, y] = CellType.Empty;
                }
            }
        }

        private void CarveCorridor(int x0, int y0, int x1, int y1, bool horizontalFirst)
        {
            if (horizontalFirst)
            {
                CarveLine(x0, y0, x1, y0);
                CarveLine(x1, y0, x1, y1);
            }
            else
            {
                CarveLine(x0, y0, x0, y1);
                CarveLine(x0, y1, x1, y1);
            }
        }

        private void CarveLine(int x0, int y0, int x1, int y1)
        {
            int dx = x1 - x0, dy = y1 - y0;
            int steps = Math.Max(Math.Abs(dx), Math.Abs(dy));
            if (steps == 0)
            {
                CarveBrush(x0, y0);
                return;
            }
            for (int i = 0; i <= steps; i++)
            {
                float t = i / (float)steps;
                int x = x0 + (int)Math.Round(dx * t);
                int y = y0 + (int)Math.Round(dy * t);
                CarveBrush(x, y);
            }
        }

        private void CarveBrush(int cx, int cy)
        {
            for (int oy = -1; oy <= 1; oy++)
                for (int ox = -1; ox <= 1; ox++)
                    if (InCarveBounds(cx + ox, cy + oy)) _cells[cx + ox, cy + oy] = CellType.Empty;
        }

        private static bool InCarveBounds(int x, int y)
        {
            return x >= 2 && y >= 2 && x < Width - 2 && y < Height - 2;
        }

        private static int ClampInt(int v, int min, int max)
        {
            return v < min ? min : (v > max ? max : v);
        }

        // ---- 玩家 ----

        private void Move(float mx, float my, float dt)
        {
            float len = (float)Math.Sqrt(mx * mx + my * my);
            if (len < 0.0001f) return;
            if (len > 1f) { mx /= len; my /= len; }

            float nx, ny;
            TryMoveEntity(PlayerX, PlayerY, PlayerRadius, mx * MoveSpeed * dt, my * MoveSpeed * dt, out nx, out ny);
            PlayerX = nx;
            PlayerY = ny;
        }

        private void Attack()
        {
            _swingTime = SwingDuration;
            for (int i = _beetles.Count - 1; i >= 0; i--)
            {
                var beetle = _beetles[i];
                float dx = beetle.X - PlayerX, dy = beetle.Y - PlayerY;
                float len = (float)Math.Sqrt(dx * dx + dy * dy);
                if (len > AttackRange || len < 0.0001f) continue;
                float dot = (dx / len) * FacingX + (dy / len) * FacingY;
                if (dot < AttackHalfArcCos) continue; // 前方 ±30°，总张角 60°
                _beetles.RemoveAt(i);
                BeetlesKilled++;
                OnBeetleKilled?.Invoke();
            }
        }

        // ---- 甲虫 ----

        private void UpdateBeetles(float dt)
        {
            if (_beetles.Count < MaxBeetles)
            {
                _spawnTimer -= dt;
                if (_spawnTimer <= 0f)
                {
                    SpawnBeetle();
                    _spawnTimer = CurrentSpawnInterval;
                }
            }
            else
            {
                _spawnTimer = 0f;
            }

            for (int i = _beetles.Count - 1; i >= 0; i--)
            {
                var beetle = _beetles[i];
                beetle.Phase += dt;

                float dx = PlayerX - beetle.X, dy = PlayerY - beetle.Y;
                float dist = (float)Math.Sqrt(dx * dx + dy * dy);
                bool chasing = beetle.Chasing ? dist <= BeetleLoseRange : dist <= BeetleChaseRange;
                beetle.Chasing = chasing;

                float speed;
                float dirX = 0f, dirY = 0f;
                if (chasing)
                {
                    speed = BeetleChaseSpeed;
                    if (dist > 0.0001f)
                    {
                        dirX = dx / dist;
                        dirY = dy / dist;
                    }
                }
                else
                {
                    speed = BeetleWanderSpeed;
                    beetle.WanderDecision -= dt;
                    float tx = beetle.TargetX - beetle.X;
                    float ty = beetle.TargetY - beetle.Y;
                    float tlen = (float)Math.Sqrt(tx * tx + ty * ty);
                    if (beetle.WanderDecision <= 0f || tlen < 0.15f)
                    {
                        PickWanderTarget(beetle);
                        beetle.WanderDecision = 0.8f + (float)_random.NextDouble() * 1.6f;
                        tx = beetle.TargetX - beetle.X;
                        ty = beetle.TargetY - beetle.Y;
                        tlen = (float)Math.Sqrt(tx * tx + ty * ty);
                    }
                    if (tlen > 0.0001f)
                    {
                        dirX = tx / tlen;
                        dirY = ty / tlen;
                    }
                }

                if (speed > 0f && (dirX != 0f || dirY != 0f))
                {
                    float ox = beetle.X, oy = beetle.Y;
                    float nx, ny;
                    TryMoveEntity(ox, oy, BeetleRadius, dirX * speed * dt, dirY * speed * dt, out nx, out ny);
                    beetle.X = nx;
                    beetle.Y = ny;
                    if (!chasing)
                    {
                        float movedSq = (nx - ox) * (nx - ox) + (ny - oy) * (ny - oy);
                        float wanted = speed * dt;
                        if (movedSq < wanted * wanted * 0.04f)
                            beetle.WanderDecision = 0f; // 撞墙就换个游走目标
                    }
                }

                dx = PlayerX - beetle.X;
                dy = PlayerY - beetle.Y;
                if (dx * dx + dy * dy <= BeetleExplosionRadius * BeetleExplosionRadius)
                {
                    _beetles.RemoveAt(i);
                    ExplodeBeetle(beetle);
                    if (GameOver) return;
                }
            }
        }

        private void PickWanderTarget(Beetle beetle)
        {
            for (int attempt = 0; attempt < 10; attempt++)
            {
                double angle = _random.NextDouble() * Math.PI * 2.0;
                float radius = 0.4f + (float)_random.NextDouble() * (BeetleWanderRadius - 0.4f);
                float tx = beetle.HomeX + (float)Math.Cos(angle) * radius;
                float ty = beetle.HomeY + (float)Math.Sin(angle) * radius;
                if (!CollidesSolid(tx, ty, BeetleRadius))
                {
                    beetle.TargetX = tx;
                    beetle.TargetY = ty;
                    return;
                }
            }
            beetle.TargetX = beetle.HomeX;
            beetle.TargetY = beetle.HomeY;
        }

        private void ExplodeBeetle(Beetle beetle)
        {
            _explosions.Add(new Explosion { X = beetle.X, Y = beetle.Y, Age = 0f });
            BeetlesExploded++;
            Health--;
            if (Health < 0) Health = 0;
            _hurtFlash = 0.35f;
            for (int i = 0; i < _ores.Count; i++) _ores[i].Progress = 0f;
            OnPlayerHurt?.Invoke();
        }

        private void UpdateExplosions(float dt)
        {
            for (int i = _explosions.Count - 1; i >= 0; i--)
            {
                _explosions[i].Age += dt;
                if (_explosions[i].Age >= ExplosionDuration) _explosions.RemoveAt(i);
            }
        }

        private void SpawnBeetle()
        {
            // 优先刷在玩家周围可见环带内（远处游走、靠近才追人），避免刷到地图另一端看不见。
            if (TrySpawnBeetleInRange(BeetleSpawnNearMin, BeetleSpawnNearMax)) return;
            if (TrySpawnBeetleInRange(5f, 14f)) return;
            TrySpawnBeetleInRange(4f, float.MaxValue);
        }

        private bool TrySpawnBeetleInRange(float minDist, float maxDist)
        {
            var candidates = new List<int>();
            float minSq = minDist * minDist;
            float maxSq = maxDist == float.MaxValue ? float.MaxValue : maxDist * maxDist;
            for (int y = 2; y < Height - 2; y++)
            {
                for (int x = 2; x < Width - 2; x++)
                {
                    if (_cells[x, y] != CellType.Empty) continue;
                    float bx = x + 0.5f, by = y + 0.5f;
                    float dx = bx - PlayerX, dy = by - PlayerY;
                    float distSq = dx * dx + dy * dy;
                    if (distSq < minSq || distSq > maxSq) continue;
                    if (CollidesSolid(bx, by, BeetleRadius)) continue;
                    candidates.Add(y * Width + x);
                }
            }
            if (candidates.Count == 0) return false;
            int pick = candidates[_random.Next(candidates.Count)];
            int px = pick % Width;
            int py = pick / Width;
            AddBeetle(px + 0.5f, py + 0.5f);
            return true;
        }

        private void AddBeetle(float x, float y)
        {
            _beetles.Add(new Beetle
            {
                X = x,
                Y = y,
                HomeX = x,
                HomeY = y,
                TargetX = x,
                TargetY = y,
                WanderDecision = (float)_random.NextDouble() * 0.8f,
                Chasing = false
            });
        }

        // ---- 采矿 ----

        private void UpdateMining(float dt)
        {
            for (int i = _ores.Count - 1; i >= 0; i--)
            {
                var ore = _ores[i];
                float dx = ore.X + 0.5f - PlayerX, dy = ore.Y + 0.5f - PlayerY;
                float dist = (float)Math.Sqrt(dx * dx + dy * dy);
                if (dist <= MineRadius)
                {
                    ore.Progress += dt;
                    if (ore.Progress >= 1f)
                    {
                        _cells[ore.X, ore.Y] = CellType.Empty;
                        _ores.RemoveAt(i);
                        OreMined++;
                        OnOreMined?.Invoke();
                        SpawnOre();
                    }
                }
                else if (ore.Progress > 0f)
                {
                    ore.Progress = 0f; // 出圈即重新挖
                }
            }
        }

        /// <summary>在洞壁表面（紧邻空地/洞道的岩石格）刷新一块矿石。</summary>
        private void SpawnOre()
        {
            var candidates = new List<int>();
            for (int y = 2; y < Height - 2; y++)
            {
                for (int x = 2; x < Width - 2; x++)
                {
                    if (_cells[x, y] != CellType.Rock) continue;
                    if (!HasEmptyNeighbor(x, y)) continue;
                    float dx = x + 0.5f - PlayerX, dy = y + 0.5f - PlayerY;
                    if (dx * dx + dy * dy < 3.2f * 3.2f) continue;
                    candidates.Add(y * Width + x);
                }
            }
            if (candidates.Count == 0) return;
            int pick = candidates[_random.Next(candidates.Count)];
            int px = pick % Width;
            int py = pick / Width;
            _cells[px, py] = CellType.Ore;
            _ores.Add(new OreNode { X = px, Y = py, Progress = 0f });
        }

        private bool HasEmptyNeighbor(int x, int y)
        {
            return CellAt(x - 1, y) == CellType.Empty || CellAt(x + 1, y) == CellType.Empty ||
                   CellAt(x, y - 1) == CellType.Empty || CellAt(x, y + 1) == CellType.Empty;
        }

        // ---- 碰撞 ----

        private static bool IsSolid(CellType type)
        {
            return type == CellType.Rock || type == CellType.Ore;
        }

        private bool CollidesSolid(float x, float y, float radius)
        {
            int minX = (int)Math.Floor(x - radius);
            int maxX = (int)Math.Floor(x + radius);
            int minY = (int)Math.Floor(y - radius);
            int maxY = (int)Math.Floor(y + radius);
            float r2 = radius * radius;
            for (int cy = minY; cy <= maxY; cy++)
            {
                for (int cx = minX; cx <= maxX; cx++)
                {
                    if (!IsSolid(CellAt(cx, cy))) continue;
                    float closestX = x < cx ? cx : (x > cx + 1f ? cx + 1f : x);
                    float closestY = y < cy ? cy : (y > cy + 1f ? cy + 1f : y);
                    float dx = x - closestX, dy = y - closestY;
                    if (dx * dx + dy * dy < r2) return true;
                }
            }
            return false;
        }

        /// <summary>分轴、细分步进的圆形碰撞移动：不会穿过墙，撞墙时可沿墙滑动。</summary>
        private void TryMoveEntity(float startX, float startY, float radius,
            float dx, float dy, out float outX, out float outY)
        {
            const float maxStep = 0.12f;
            float maxDelta = Math.Max(Math.Abs(dx), Math.Abs(dy));
            int steps = (int)Math.Ceiling(maxDelta / maxStep);
            if (steps < 1) steps = 1;
            float sx = dx / steps;
            float sy = dy / steps;
            float x = startX, y = startY;
            for (int i = 0; i < steps; i++)
            {
                if (sx != 0f)
                {
                    float nx = x + sx;
                    if (!CollidesSolid(nx, y, radius)) x = nx;
                }
                if (sy != 0f)
                {
                    float ny = y + sy;
                    if (!CollidesSolid(x, ny, radius)) y = ny;
                }
            }
            outX = x;
            outY = y;
        }

        private static float Noise(int x, int y, int seed)
        {
            unchecked
            {
                int h = x * 73856093 ^ y * 19349663 ^ seed * 83492791;
                h = (h ^ (h >> 13)) * 1274126177;
                h ^= h >> 16;
                return (h & 0x7fffffff) / (float)int.MaxValue;
            }
        }
    }
}
