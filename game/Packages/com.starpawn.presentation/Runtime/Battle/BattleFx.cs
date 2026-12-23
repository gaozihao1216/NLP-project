// 战斗瞬时特效：程序化贴图图集 + 加色着色器 + 单网格合批。
//
// 口径（2026-12-22 改造，替代旧的「CreatePrimitive 球体 + 每命中新建材质」实现）：
//   · 所有闪光 / 冲击环 / 星芒 / 拖尾 / 光束都是加色四边形，每帧重建到一个动态 Mesh，
//     整场瞬时特效只占 1 个 draw call。
//   · 贴图图集由 FxAtlas 运行时生成（无美术资产）；着色器在 Resources/FX/StarPawnFxAdditive。
//   · 池固定上限 MaxQuads，超限环形覆盖最旧的一条——齐射 / 连爆不会无上限堆积。
//   · 尺寸单位 = km（与 SimMath 同口径）；寿命都很短（0.1–0.6 s），高速交汇下残留会被镜头甩掉。
//   · 相机取 Camera.main（BattleSceneController 建的相机带 MainCamera tag）；拿不到相机时只老化不绘制。
//   · 随机量走内部 LCG（不用 UnityEngine.Random）：同一串调用得到同一串视觉，便于复现。
//
// 调用约定：外部在 FixedUpdate（事件）或 Update（视图）里调 Flash / Beam / Ring / ... 压入池，
// 本组件在自己的 Update 里推进老化并重建网格。AddComponent 后无需手动初始化。

using System.Collections.Generic;
using UnityEngine;
using StarPawn.Combat.Contracts;
using StarPawn.Foundation;
// Unity 6 的 UnityEngine 里也有 EntityId（Entities 包），不加别名会 CS0104 歧义。
using EntityId = StarPawn.Foundation.EntityId;

namespace StarPawn.Presentation
{
    public class BattleFx : MonoBehaviour
    {
        /// <summary>单帧最多绘制的加色四边形数。超限时覆盖最旧的。</summary>
        public const int MaxQuads = 1024;

        private const byte ModeBillboard = 0; // 朝向相机的方片（可绕视线旋转）
        private const byte ModeStreak = 1;    // 沿 Axis 拉伸、绕轴朝向相机的条带
        private const byte ModeRing = 2;      // 垂直于 Axis 的平面内方片（Axis 为零则正对相机）
        private const byte ModeBeam = 3;      // 从 Pos 到 End 的光束带

        private struct Quad
        {
            public Vector3 Pos;
            public Vector3 End;    // 仅 Beam
            public Vector3 Axis;   // Streak 的方向 / Ring 的法线
            public Vector3 Vel;    // 火花位移（km/s）
            public Color Color;
            public float Age;
            public float Life;
            public float Size;     // Billboard: 直径；Streak/Beam: 长度；Ring: 起始直径
            public float Width;    // Streak/Beam 宽度
            public float Grow;     // 寿命结束时相对 Size/Width 的倍率（缓出）
            public float FadePow;  // alpha = a * (1 - t)^FadePow
            public float Rot;      // 屏幕内旋转（弧度）
            public float Spin;     // 旋转速度（弧度/秒）
            public float Drag;     // 速度阻尼（1/s）
            public byte Tex;
            public byte Mode;
        }

        private readonly Quad[] _quads = new Quad[MaxQuads];
        private int _count;
        private int _overwrite;
        private uint _seed = 0x9E3779B9u;

        // 持续型特效（引擎尾焰 / RCS / 蓄力聚能）：每帧由视图 Sync 重建，不进老化池。
        // 双缓冲：Sync 写 _persistNext，Update 画上一帧收齐的 _persist（1 帧延迟，肉眼无感）。
        private List<Quad> _persist = new List<Quad>(192);
        private List<Quad> _persistNext = new List<Quad>(192);
        private readonly Dictionary<EntityId, EngineState> _engines = new Dictionary<EntityId, EngineState>();
        private readonly Dictionary<string, ChargeState> _charges = new Dictionary<string, ChargeState>();
        private float _dustAcc;

        private struct ProjTrack
        {
            public Vector3 Pos;
            public Vector3 Dir;
        }

        private readonly Dictionary<EntityId, ProjTrack> _projTracks = new Dictionary<EntityId, ProjTrack>();
        private readonly HashSet<EntityId> _projSeen = new HashSet<EntityId>();
        private readonly List<EntityId> _projDead = new List<EntityId>();

        private sealed class EngineState
        {
            public float Flame;   // 主推进焰 0..1（平滑）
            public float Retro;   // 反推焰 0..1（平滑）
            public float RcsYaw, RcsPitch, RcsRoll;
            public float Seed;
        }

        private sealed class ChargeState
        {
            public float Level;   // 蓄力显示强度 0..1（回落平滑）
            public float Seed;
        }

        private bool _initTried;
        private bool _ready;
        private Mesh _mesh;
        private MeshFilter _filter;
        private MeshRenderer _renderer;
        private Material _material;
        private Texture2D _atlas;

        private readonly List<Vector3> _verts = new List<Vector3>(MaxQuads * 4);
        private readonly List<Vector2> _uvs = new List<Vector2>(MaxQuads * 4);
        private readonly List<Color> _cols = new List<Color>(MaxQuads * 4);
        private readonly List<int> _tris = new List<int>(MaxQuads * 6);

        // ------------------------------------------------------------------ 公开特效入口

        /// <summary>闪光：亮核 + 柔光两层。size 为柔光直径（km），沿用旧接口口径。</summary>
        public void Flash(Vector3 pos, Color color, float size, float life = 0.22f)
        {
            float rot = Rand01() * 6.2831853f;
            Push(new Quad
            {
                Mode = ModeBillboard, Tex = (byte)FxTex.Core, Pos = pos,
                Size = size * 0.5f, Grow = 1.6f, Rot = rot,
                Color = WithAlpha(Lighten(color, 0.8f), color.a),
                Life = life * 0.7f, FadePow = 1.6f
            });
            Push(new Quad
            {
                Mode = ModeBillboard, Tex = (byte)FxTex.Glow, Pos = pos,
                Size = size * 1.2f, Grow = 1.45f, Rot = rot,
                Color = WithAlpha(color, color.a * 0.9f),
                Life = life, FadePow = 2.2f
            });
        }

        /// <summary>单层柔光（尾焰余晖、命中点光晕、引擎待机辉光）。</summary>
        public void Glow(Vector3 pos, Color color, float size, float life = 0.25f, float grow = 1.4f)
        {
            Push(new Quad
            {
                Mode = ModeBillboard, Tex = (byte)FxTex.Glow, Pos = pos,
                Size = size, Grow = grow, Rot = Rand01() * 6.2831853f,
                Color = color, Life = life, FadePow = 2.0f
            });
        }

        /// <summary>冲击环 / 护盾涟漪：从 startSize 直径扩到 endSize，法线为 normal（零 = 正对相机）。</summary>
        public void Ring(Vector3 pos, Vector3 normal, Color color, float startSize, float endSize, float life,
            FxTex tex = FxTex.Ring)
        {
            float s = Mathf.Max(0.01f, startSize);
            Push(new Quad
            {
                Mode = ModeRing, Tex = (byte)tex, Pos = pos, Axis = normal,
                Size = s, Grow = Mathf.Max(0.05f, endSize) / s,
                Color = color, Life = life, FadePow = 1.5f
            });
        }

        /// <summary>星芒（炮口焰主形）。</summary>
        public void Star(Vector3 pos, Color color, float size, float life = 0.12f)
        {
            Push(new Quad
            {
                Mode = ModeBillboard, Tex = (byte)FxTex.Star, Pos = pos,
                Size = size, Grow = 1.35f, Rot = Rand01() * 6.2831853f,
                Color = color, Life = life, FadePow = 1.8f
            });
        }

        /// <summary>定长拖尾条带（静态，不移动）：中心在 pos、沿 dir 长 length、宽 width。</summary>
        public void Streak(Vector3 pos, Vector3 dir, float length, float width, Color color, float life, float grow = 1f)
        {
            Push(new Quad
            {
                Mode = ModeStreak, Tex = (byte)FxTex.Streak, Pos = pos, Axis = dir,
                Size = length, Width = width, Grow = grow,
                Color = color, Life = life, FadePow = 1.4f
            });
        }

        /// <summary>单枚火花：沿 vel 飞、带阻尼，自身拉成一条短亮丝。</summary>
        public void Spark(Vector3 pos, Vector3 vel, Color color, float width, float life, float drag = 2.2f)
        {
            float sp = vel.magnitude;
            Vector3 axis = sp > 1e-4f ? vel / sp : Vector3.forward;
            float len = Mathf.Clamp(sp * 0.04f, width * 2f, width * 10f);
            Push(new Quad
            {
                Mode = ModeStreak, Tex = (byte)FxTex.Streak, Pos = pos, Axis = axis, Vel = vel, Drag = drag,
                Size = len, Width = width, Grow = 0.35f,
                Color = color, Life = life, FadePow = 1.3f
            });
        }

        /// <summary>一簇火花：biasDir 为零时全向飞散，否则偏向该方向。</summary>
        public void Sparks(Vector3 pos, Vector3 biasDir, Color color, int count, float speed, float width, float life)
        {
            if (count <= 0) return;
            for (int i = 0; i < count; i++)
            {
                Vector3 d = RandomDir(biasDir, 0.65f);
                float s = speed * (0.35f + 0.65f * Rand01());
                Spark(pos, d * s, color, width * (0.6f + 0.6f * Rand01()), life * (0.5f + 0.5f * Rand01()));
            }
        }

        /// <summary>炮口焰：星芒 + 柔光 + 沿炮口方向的一小段喷流。</summary>
        public void MuzzleFlash(Vector3 pos, Vector3 dir, Color color, float size, float life = 0.12f)
        {
            Star(pos, color, size * 1.3f, life);
            Glow(pos, color, size * 1.5f, life * 1.2f, 1.3f);
            if (dir.sqrMagnitude > 1e-6f)
            {
                Vector3 d = dir.normalized;
                Streak(pos + d * (size * 0.55f), d, size * 2.2f, size * 0.55f,
                    WithAlpha(Lighten(color, 0.5f), color.a), life * 0.8f, 0.35f);
            }
        }

        /// <summary>光束（兼容旧调用）：默认青白色、0.42 km 外层宽。</summary>
        public void Beam(Vector3 start, Vector3 end)
        {
            Beam(start, end, 0.42f, new Color(0.3f, 0.95f, 1f), 0.24f);
        }

        /// <summary>光束：外层柔光 + 亮核两层条带，命中点爆闪、起点柔光。</summary>
        public void Beam(Vector3 start, Vector3 end, float width, Color color, float life = 0.24f)
        {
            Push(new Quad
            {
                Mode = ModeBeam, Tex = (byte)FxTex.Beam, Pos = start, End = end,
                Width = width * 1.9f, Color = WithAlpha(color, color.a * 0.55f),
                Life = life, FadePow = 1.8f
            });
            Push(new Quad
            {
                Mode = ModeBeam, Tex = (byte)FxTex.Beam, Pos = start, End = end,
                Width = width * 0.55f, Color = WithAlpha(Lighten(color, 0.85f), color.a),
                Life = life * 0.8f, FadePow = 1.1f
            });
            Flash(end, color, width * 4.2f, life * 1.1f);
            Glow(start, color, width * 3.2f, life * 0.8f, 1.25f);
        }

        /// <summary>击沉 / 大爆炸：爆闪 + 双层冲击环 + 火花 + 余烬烟团。size 为爆闪直径量级（km）。</summary>
        public void Explosion(Vector3 pos, Color color, float size, float life = 0.6f)
        {
            Flash(pos, color, size, life * 0.6f);
            Ring(pos, Vector3.zero, WithAlpha(Lighten(color, 0.35f), 0.9f), size * 0.25f, size * 2.2f, life);
            Ring(pos, Vector3.zero, WithAlpha(color, 0.55f), size * 0.1f, size * 1.3f, life * 0.7f);
            Sparks(pos, Vector3.zero, new Color(1f, 0.8f, 0.45f, 1f), 18, size * 2.2f,
                Mathf.Max(0.07f, size * 0.04f), life * 1.4f);
            // 余烬辉光：比爆闪活得久，爆炸过后原地留一团慢慢暗下去的暖光。
            Glow(pos, WithAlpha(color, 0.32f), size * 0.8f, life * 2.2f, 1.35f);
            Push(new Quad
            {
                Mode = ModeBillboard, Tex = (byte)FxTex.Puff, Pos = pos,
                Size = size * 1.1f, Grow = 1.9f, Rot = Rand01() * 6.2831853f,
                Spin = (Rand01() - 0.5f) * 0.6f,
                Color = new Color(color.r * 0.45f, color.g * 0.35f, color.b * 0.3f, 0.35f),
                Life = life * 2.2f, FadePow = 1.6f
            });
        }

        /// <summary>护盾受击：着弹面六边形网格贴片 + 面内涟漪环 + 冷青点光 + 少量向外溅的冷色火花。faceDr 决定亮度。</summary>
        public void ShieldHit(Vector3 pos, Vector3 normal, float faceDr, float size)
        {
            Color cool = new Color(0.45f, 0.85f, 1f, 1f);
            float k = 0.5f + 0.5f * Mathf.Clamp01(faceDr / 0.85f);
            float rot = Rand01() * 6.2831853f;
            Vector3 n = normal.sqrMagnitude > 1e-8f ? normal.normalized : Vector3.forward;
            Push(new Quad
            {
                Mode = ModeRing, Tex = (byte)FxTex.Hex, Pos = pos + n * (size * 0.05f), Axis = n,
                Size = size * 0.45f, Grow = 2.6f, Rot = rot,
                Color = WithAlpha(cool, 0.8f * k), Life = 0.32f, FadePow = 1.3f
            });
            Ring(pos + n * (size * 0.05f), n, WithAlpha(Lighten(cool, 0.55f), 0.95f * k), size * 0.18f, size * 2.0f, 0.30f);
            Glow(pos + n * (size * 0.08f), WithAlpha(cool, 0.85f * k), size * 0.95f, 0.20f, 1.35f);
            Sparks(pos, n, new Color(0.65f, 0.9f, 1f, 1f), 4, size * 1.3f, Mathf.Max(0.03f, size * 0.03f), 0.24f);
        }

        /// <summary>破盾：六边形网格护盾面 + 冲击环 + 冷青爆闪，表达「这一面盾没了」。</summary>
        public void ShieldBreak(Vector3 pos, float size)
        {
            Color cool = new Color(0.45f, 0.85f, 1f, 1f);
            Push(new Quad
            {
                Mode = ModeBillboard, Tex = (byte)FxTex.Hex, Pos = pos,
                Size = size * 0.6f, Grow = 2.6f, Rot = Rand01() * 6.2831853f,
                Spin = (Rand01() - 0.5f) * 0.8f,
                Color = WithAlpha(cool, 0.85f), Life = 0.5f, FadePow = 1.2f
            });
            Ring(pos, Vector3.zero, WithAlpha(Lighten(cool, 0.5f), 0.9f), size * 0.3f, size * 2.6f, 0.45f);
            Ring(pos, Vector3.zero, WithAlpha(cool, 0.5f), size * 0.2f, size * 1.7f, 0.3f);
            Flash(pos, cool, size * 1.1f, 0.3f);
            Sparks(pos, Vector3.zero, new Color(0.6f, 0.9f, 1f, 1f), 10, size * 0.9f, size * 0.05f, 0.35f);
        }

        /// <summary>复盾：外圈冷青环向内收拢再散开，表达「护盾重新包上来」。</summary>
        public void ShieldRestore(Vector3 pos, float size)
        {
            Color cool = new Color(0.45f, 0.85f, 1f, 1f);
            Ring(pos, Vector3.zero, WithAlpha(cool, 0.7f), size * 1.4f, size * 0.5f, 0.5f);
            Ring(pos, Vector3.zero, WithAlpha(Lighten(cool, 0.5f), 0.5f), size * 0.4f, size * 1.2f, 0.4f);
        }

        /// <summary>
        /// 运动尘埃流：相机前方纵深里按航速反向流过的加色细条（不是实体陨石，避免和可撞陨石混淆）。
        /// 只在玩家旗舰且航速超过 12% 最大航速时出现，密度随航速到 57% 满；相对速度夸大 3.5–6 倍
        /// （舰的极限航速只有 2 km/s，按真实速度粒子几乎停在原地）。寿命 0.22–0.44 s，封顶在池上限内。
        /// </summary>
        public void SyncSpeedDust(ShipSnapshot s, ShipView view)
        {
            if (s == null || view == null) return;
            if (!s.IsAlly || s.Role != SquadRole.Flagship || !s.IsAlive) return;

            float dt = Time.deltaTime;
            if (dt < 0f) dt = 0f;
            if (dt > 0.1f) dt = 0.1f;
            if (dt <= 0f) return;

            Camera cam = Camera.main;
            if (cam == null) return;

            float speed = Mathf.Sqrt(s.Vx * s.Vx + s.Vy * s.Vy + s.Vz * s.Vz);
            float maxSpeed = s.MaxSpeedKps > 0.05f ? s.MaxSpeedKps : 2f;
            float speed01 = speed / maxSpeed;
            if (speed01 < 0.12f) { _dustAcc = 0f; return; }
            if (speed01 > 1.2f) speed01 = 1.2f;

            Vector3 dir = new Vector3(s.Vx, s.Vy, s.Vz) / speed;

            Transform ct = cam.transform;
            Vector3 camPos = ct.position;
            Vector3 camFwd = ct.forward;
            Vector3 camRight = ct.right;
            Vector3 camUp = ct.up;
            float camDist = Vector3.Distance(camPos, view.transform.position);
            if (camDist < 1f) camDist = 12f;

            // 密度随速度：12% 起出现，57% 以上满密度（极限航速 2 km/s 下 1.2 km/s 就能看满）。
            float density = Mathf.Clamp01((speed01 - 0.12f) / 0.45f);
            _dustAcc += (30f + 190f * density) * dt;
            int guard = 0;
            while (_dustAcc >= 1f && guard < 24)
            {
                _dustAcc -= 1f;
                guard++;
                // 相机前方纵深 + 横向铺开，铺满画面而不是只挤在舰体中心以为没出效果。
                float depth = camDist * (0.15f + 1.5f * Rand01());
                float sx = (Rand01() * 2f - 1f) * 0.55f * camDist;
                float sy = (Rand01() * 2f - 1f) * 0.32f * camDist;
                Vector3 p = camPos + camFwd * depth + camRight * sx + camUp * sy;

                // 相对速度 = 3.5–6 倍航速：极限航速只有 2 km/s，按真实速度算粒子几乎停着不动。
                Vector3 v = -dir * (speed * (3.5f + 2.5f * Rand01()));
                float k = 0.55f + 0.45f * density;
                float len = (1.0f + 2.0f * Rand01()) * k + 0.4f;
                float w = 0.06f + 0.07f * Rand01();
                bool warm = Rand01() < 0.15f;
                Color c = warm
                    ? new Color(1f, 0.88f, 0.72f, 0.30f + 0.28f * Rand01())
                    : new Color(0.68f, 0.84f, 1f, 0.28f + 0.32f * Rand01());
                Push(new Quad
                {
                    Mode = ModeStreak, Tex = (byte)FxTex.Streak, Pos = p, Axis = dir,
                    Vel = v, Drag = 0f, Size = len, Width = w, Grow = 1.2f,
                    Color = c, Life = 0.22f + 0.22f * Rand01(), FadePow = 1.1f
                });
            }
        }

        /// <summary>
        /// 弹丸曳光：每帧给每颗在飞弹丸挂两层加色拖尾（外层柔光 + 亮核），方向取快照位移差。
        /// 30 Hz 快照在两帧之间会重复，重复帧沿用上次方向；制导弹橙红、被热诱弹诱偏后转灰。
        /// 弹丸位置本身仍由 ProjectileView 的球体表示。
        /// </summary>
        public void SyncProjectiles(ProjectileSnapshot[] list)
        {
            if (list == null || list.Length == 0)
            {
                _projTracks.Clear();
                return;
            }
            _projSeen.Clear();
            for (int i = 0; i < list.Length; i++)
            {
                ProjectileSnapshot p = list[i];
                Vector3 pos = SimMath.ToWorld(p.X, p.Y, p.Z);
                _projSeen.Add(p.ProjectileId);

                ProjTrack tr;
                if (!_projTracks.TryGetValue(p.ProjectileId, out tr))
                    tr = new ProjTrack { Pos = pos, Dir = Vector3.forward };
                Vector3 d = pos - tr.Pos;
                if (d.sqrMagnitude > 0.01f) tr.Dir = d.normalized;
                tr.Pos = pos;
                _projTracks[p.ProjectileId] = tr;

                float len = 2.6f;
                float w = 0.2f;
                Color outer, core;
                if (p.Decoyed)
                {
                    outer = new Color(0.55f, 0.58f, 0.65f, 0.32f);
                    core = new Color(0.8f, 0.82f, 0.86f, 0.45f);
                    len = 1.6f;
                    w = 0.12f;
                }
                else if (p.Guided)
                {
                    outer = new Color(1f, 0.5f, 0.28f, 0.6f);
                    core = new Color(1f, 0.86f, 0.66f, 0.95f);
                }
                else
                {
                    outer = new Color(1f, 0.72f, 0.34f, 0.55f);
                    core = new Color(1f, 0.94f, 0.78f, 0.95f);
                }

                Vector3 center = pos - tr.Dir * (len * 0.35f);
                PushPersist(new Quad
                {
                    Mode = ModeStreak, Tex = (byte)FxTex.Streak, Pos = center, Axis = tr.Dir,
                    Size = len, Width = w, Color = outer, Life = 1f, FadePow = 0f
                });
                PushPersist(new Quad
                {
                    Mode = ModeStreak, Tex = (byte)FxTex.Streak, Pos = center, Axis = tr.Dir,
                    Size = len * 0.7f, Width = w * 0.45f, Color = core, Life = 1f, FadePow = 0f
                });
            }

            _projDead.Clear();
            foreach (KeyValuePair<EntityId, ProjTrack> kv in _projTracks)
                if (!_projSeen.Contains(kv.Key)) _projDead.Add(kv.Key);
            for (int i = 0; i < _projDead.Count; i++) _projTracks.Remove(_projDead[i]);
        }

        /// <summary>重开局时清场。</summary>
        public void ClearAll()
        {
            _count = 0;
            _overwrite = 0;
            _persist.Clear();
            _persistNext.Clear();
            _engines.Clear();
            _charges.Clear();
            _projTracks.Clear();
            _dustAcc = 0f;
            if (_ready && _renderer != null) _renderer.enabled = false;
        }

        // ------------------------------------------------------------------ 持续型特效（每帧由 BattleViewRegistry.Sync 调用）

        /// <summary>
        /// 引擎尾焰 + 反推焰 + RCS 姿控喷口。每帧调用一次，平滑与闪烁状态按 ShipId 存在本组件里。
        /// 驱动口径：ThrustSetpoint 是本 tick 实际生效档位（不是玩家按键）；PropulsionLocked 时无焰。
        /// 位置/姿态取 view.transform（含护航舰换位过渡的插值），不直接用快照，焰才贴得住舰体。
        /// </summary>
        public void SyncEngine(ShipSnapshot s, ShipView view)
        {
            if (s == null || view == null) return;

            EngineState st;
            if (!_engines.TryGetValue(s.ShipId, out st))
            {
                st = new EngineState { Seed = (s.ShipId.ToString().GetHashCode() & 0xFFFF) / 65535f * 6.2831853f };
                _engines[s.ShipId] = st;
            }

            float dt = Time.deltaTime;
            if (dt < 0f) dt = 0f;
            if (dt > 0.1f) dt = 0.1f;

            if (!s.IsAlive)
            {
                st.Flame = 0f;
                st.Retro = 0f;
                st.RcsYaw = 0f;
                st.RcsPitch = 0f;
                st.RcsRoll = 0f;
                return;
            }

            // 档位范围 −0.5..1：正档位主推进，负档位舰首反推。能源锁定（熄火）时一律无焰。
            float forward = 0f;
            float retro = 0f;
            if (!s.PropulsionLocked)
            {
                if (s.ThrustSetpoint > 0f) forward = Mathf.Clamp01(s.ThrustSetpoint);
                else if (s.ThrustSetpoint < 0f) retro = Mathf.Clamp01(-s.ThrustSetpoint * 2f);
            }
            // 上升快、回落慢：松键后尾焰收一截余焰，不会硬切。
            st.Flame = Approach(st.Flame, forward, dt, 14f, 6f);
            st.Retro = Approach(st.Retro, retro, dt, 14f, 6f);

            float yawT = Mathf.Abs(s.YawRate) > 0.3f ? Mathf.Clamp01(Mathf.Abs(s.YawRate) / 5f) : 0f;
            float pitchT = Mathf.Abs(s.PitchRate) > 0.3f ? Mathf.Clamp01(Mathf.Abs(s.PitchRate) / 5f) : 0f;
            float rollT = Mathf.Abs(s.RollRate) > 0.3f ? Mathf.Clamp01(Mathf.Abs(s.RollRate) / 8f) : 0f;
            st.RcsYaw = Approach(st.RcsYaw, yawT, dt, 18f, 7f);
            st.RcsPitch = Approach(st.RcsPitch, pitchT, dt, 18f, 7f);
            st.RcsRoll = Approach(st.RcsRoll, rollT, dt, 18f, 7f);

            Transform tr = view.transform;
            Vector3 pos = tr.position;
            Quaternion rot = tr.rotation;
            float len = view.VisualLength;
            float hw = view.BodyHalfWidth;
            float hh = view.BodyHalfHeight;
            Color accent = view.AccentColor;
            float t = Time.time;

            // 主推进尾焰：从模型挂点（HP_Engine_Main_L/R）出，每个喷口一束锥形焰。
            // 喷口直径按两挂点间距取；焰长 0.12→0.44 倍舰长随档位，外焰宽约 1.2 倍喷口间距——不再是细线。
            if (st.Flame > 0.02f)
            {
                float flick = 0.93f + 0.05f * Mathf.Sin(t * 43f + st.Seed) + 0.03f * Mathf.Sin(t * 71f + st.Seed * 2.7f);
                float mouth = view.EngineSpacing * (0.52f + 0.14f * st.Flame) * flick;
                float plumeLen = len * (0.12f + 0.32f * st.Flame) * flick;
                float alpha = 0.55f + 0.45f * st.Flame;
                Vector3 back = rot * new Vector3(0f, 0f, -1f);
                EmitPlume(pos + rot * view.EngineLocalL, back, plumeLen, mouth, accent, alpha, st.Seed);
                EmitPlume(pos + rot * view.EngineLocalR, back, plumeLen * 0.97f, mouth, accent, alpha, st.Seed + 1.7f);
            }

            // 负档位：舰首炮口挂点处反推喷口朝 +Z 喷。
            if (st.Retro > 0.02f)
            {
                float flick = 0.93f + 0.05f * Mathf.Sin(t * 47f + st.Seed * 1.3f);
                float mouth = view.EngineSpacing * (0.40f + 0.10f * st.Retro) * flick;
                float plumeLen = len * (0.08f + 0.18f * st.Retro) * flick;
                float alpha = 0.5f + 0.4f * st.Retro;
                Vector3 fwd = rot * new Vector3(0f, 0f, 1f);
                // HP_Muzzle_Fore 是炮口挂点（在舰体内部）；反推喷口只借它的 x/y，z 放到舰首表面。
                Vector3 rl = new Vector3(view.RetroLocalL.x, view.RetroLocalL.y, view.NoseLocal.z);
                Vector3 rr = new Vector3(view.RetroLocalR.x, view.RetroLocalR.y, view.NoseLocal.z);
                EmitPlume(pos + rot * rl, fwd, plumeLen, mouth, accent, alpha, st.Seed + 3.1f);
                EmitPlume(pos + rot * rr, fwd, plumeLen, mouth, accent, alpha, st.Seed + 4.9f);
            }

            // RCS 姿控小喷口：只给转向的一对力偶，短促、冷白，和主尾焰区分开。
            float rcsLen = len * 0.075f;
            float rcsW = Mathf.Max(0.03f, hw * 0.12f);
            Vector3 bodyTail = view.TailLocal;
            Vector3 bodyNose = view.NoseLocal;
            if (st.RcsYaw > 0.03f)
            {
                float sgn = s.YawRate > 0f ? 1f : -1f;
                Vector3 bowPt = pos + rot * new Vector3(sgn * hw * 0.95f, bodyNose.y, bodyNose.z);
                Vector3 sternPt = pos + rot * new Vector3(-sgn * hw * 0.95f, bodyTail.y, bodyTail.z);
                EmitRcs(bowPt, rot * new Vector3(-sgn, 0f, 0f), rcsLen * (0.5f + 0.5f * st.RcsYaw), rcsW, st.RcsYaw);
                EmitRcs(sternPt, rot * new Vector3(sgn, 0f, 0f), rcsLen * (0.5f + 0.5f * st.RcsYaw), rcsW, st.RcsYaw);
            }
            if (st.RcsPitch > 0.03f)
            {
                float sgn = s.PitchRate > 0f ? 1f : -1f;
                Vector3 bowPt = pos + rot * new Vector3(bodyNose.x, sgn * hh * 0.95f, bodyNose.z);
                Vector3 sternPt = pos + rot * new Vector3(bodyTail.x, -sgn * hh * 0.95f, bodyTail.z);
                EmitRcs(bowPt, rot * new Vector3(0f, -sgn, 0f), rcsLen * (0.5f + 0.5f * st.RcsPitch), rcsW, st.RcsPitch);
                EmitRcs(sternPt, rot * new Vector3(0f, sgn, 0f), rcsLen * (0.5f + 0.5f * st.RcsPitch), rcsW, st.RcsPitch);
            }
            if (st.RcsRoll > 0.03f)
            {
                float sgn = s.RollRate > 0f ? 1f : -1f;
                Vector3 leftPt = pos + rot * new Vector3(-sgn * hw * 0.9f, bodyTail.y, bodyTail.z * 0.55f);
                Vector3 rightPt = pos + rot * new Vector3(sgn * hw * 0.9f, bodyTail.y, bodyTail.z * 0.55f);
                EmitRcs(leftPt, rot * new Vector3(0f, -sgn, 0f), rcsLen * (0.5f + 0.5f * st.RcsRoll), rcsW, st.RcsRoll);
                EmitRcs(rightPt, rot * new Vector3(0f, sgn, 0f), rcsLen * (0.5f + 0.5f * st.RcsRoll), rcsW, st.RcsRoll);
            }
        }

        /// <summary>
        /// 光束炮蓄力聚能：逐座读 TurretSnapshot.Charge01（0..1，仿真按 ChargeSeconds 推进），
        /// 在炮口（MountLocal，舰体坐标）画聚能核 + 收拢环；Charge01 回落时 0.12 s 内泄掉。
        /// 蓄满后的开火表现仍由 Fire 事件的 Beam 负责。
        /// </summary>
        public void SyncCharge(ShipSnapshot s, ShipView view)
        {
            if (s == null || view == null || s.Turrets == null) return;

            Transform tr = view.transform;
            Vector3 pos = tr.position;
            Quaternion rot = tr.rotation;
            float len = view.VisualLength;
            float t = Time.time;
            float dt = Time.deltaTime;
            if (dt < 0f) dt = 0f;
            if (dt > 0.1f) dt = 0.1f;

            for (int i = 0; i < s.Turrets.Length; i++)
            {
                TurretSnapshot tq = s.Turrets[i];
                if (tq == null || tq.Kind != WeaponKind.Beam) continue;

                string key = s.ShipId.ToString() + "|" + tq.TurretId;
                ChargeState cs;
                if (!_charges.TryGetValue(key, out cs))
                {
                    cs = new ChargeState { Seed = (key.GetHashCode() & 0xFFFF) / 65535f * 6.2831853f };
                    _charges[key] = cs;
                }

                float target = s.IsAlive && tq.Charge01 > 0.001f ? Mathf.Clamp01(tq.Charge01) : 0f;
                // 上升直接跟仿真（线性涨），只对回落做平滑，避免目标丢失/熄火时硬切。
                if (target >= cs.Level) cs.Level = target;
                else cs.Level = Approach(cs.Level, target, dt, 0f, 9f);
                if (cs.Level <= 0.01f) continue;

                float lvl = cs.Level;
                float pulse = 0.88f + 0.12f * Mathf.Sin(t * (18f + 26f * lvl) + cs.Seed);
                Vector3 muzzle = pos + rot * new Vector3(tq.MountLocal.X, tq.MountLocal.Y, tq.MountLocal.Z);
                Color cool = new Color(0.5f, 0.92f, 1f, 1f);

                // 聚能核：随蓄力长大变亮
                PushPersist(new Quad
                {
                    Mode = ModeBillboard, Tex = (byte)FxTex.Glow, Pos = muzzle,
                    Size = len * (0.05f + 0.13f * lvl) * pulse,
                    Color = WithAlpha(cool, 0.30f + 0.55f * lvl), Life = 1f, FadePow = 0f
                });
                PushPersist(new Quad
                {
                    Mode = ModeBillboard, Tex = (byte)FxTex.Core, Pos = muzzle,
                    Size = len * (0.03f + 0.07f * lvl) * pulse, Rot = cs.Seed + t * (1.2f + 2.4f * lvl),
                    Color = new Color(0.92f, 0.99f, 1f, 0.35f + 0.6f * lvl), Life = 1f, FadePow = 0f
                });
                // 收拢环：越接近蓄满越小越亮，表达「能量往里收」
                PushPersist(new Quad
                {
                    Mode = ModeBillboard, Tex = (byte)FxTex.Ring, Pos = muzzle,
                    Size = len * (0.30f - 0.20f * lvl) * pulse,
                    Color = WithAlpha(cool, 0.55f * lvl + 0.15f), Life = 1f, FadePow = 0f
                });
                // 蓄满前最后 25%：星芒开始冒出，提示「马上能打」
                if (lvl > 0.75f)
                {
                    float k = (lvl - 0.75f) / 0.25f;
                    PushPersist(new Quad
                    {
                        Mode = ModeBillboard, Tex = (byte)FxTex.Star, Pos = muzzle,
                        Size = len * (0.10f + 0.10f * k), Rot = cs.Seed + t * 0.9f,
                        Color = new Color(0.9f, 0.98f, 1f, 0.75f * k), Life = 1f, FadePow = 0f
                    });
                }
            }
        }

        private void EmitPlume(Vector3 nozzle, Vector3 dir, float length, float mouth, Color accent, float alpha, float seed)
        {
            // Plume 贴图：u=1 端（喷口）最宽最亮，向尾端收细变暗。ModeStreak 的 +Axis 端对应 u=1，
            // 所以四边形中心放在 nozzle 的反向，让喷口对齐 +half 端。
            float pulse = 0.96f + 0.04f * Mathf.Sin(Time.time * 39f + seed * 2.1f);
            length *= pulse;
            float hazeLen = length * 0.72f;
            float coreLen = length * 0.42f;
            // 引擎挂点（HP_Engine_Main_L/R）在喷口凹槽里、比舰体尾面还靠前，沿喷流方向推出一小段，
            // 否则喷口光斑会被尾面挡掉（ZTest LEqual），只剩远处一截焰。
            Vector3 start = nozzle + dir * (mouth * 0.55f);

            // 外层柔光雾（比火焰更宽更长，低 alpha）
            PushPersist(new Quad
            {
                Mode = ModeStreak, Tex = (byte)FxTex.Plume, Pos = start - dir * (hazeLen * 0.5f), Axis = dir,
                Size = hazeLen, Width = mouth * 2.9f,
                Color = WithAlpha(accent, 0.26f * alpha), Life = 1f, FadePow = 0f
            });
            // 中层火焰
            PushPersist(new Quad
            {
                Mode = ModeStreak, Tex = (byte)FxTex.Plume, Pos = start - dir * (length * 0.5f), Axis = dir,
                Size = length, Width = mouth * 1.75f,
                Color = WithAlpha(Lighten(accent, 0.5f), 0.66f * alpha), Life = 1f, FadePow = 0f
            });
            // 亮核：短而细、近白，贴喷口
            PushPersist(new Quad
            {
                Mode = ModeStreak, Tex = (byte)FxTex.Plume, Pos = start - dir * (coreLen * 0.5f), Axis = dir,
                Size = coreLen, Width = mouth * 0.95f,
                Color = new Color(1f, 0.97f, 0.92f, 0.95f * alpha), Life = 1f, FadePow = 0f
            });
            // 喷口光斑 + 亮核：盖住模型喷口硬边，读得出「这里在喷」
            PushPersist(new Quad
            {
                Mode = ModeBillboard, Tex = (byte)FxTex.Glow, Pos = start + dir * (mouth * 0.06f),
                Size = mouth * 2.3f,
                Color = WithAlpha(Lighten(accent, 0.7f), 0.9f * alpha), Life = 1f, FadePow = 0f
            });
            PushPersist(new Quad
            {
                Mode = ModeBillboard, Tex = (byte)FxTex.Core, Pos = start + dir * (mouth * 0.08f),
                Size = mouth * 1.05f,
                Color = new Color(0.94f, 0.98f, 1f, 0.9f * alpha), Life = 1f, FadePow = 0f
            });
        }

        private void EmitRcs(Vector3 point, Vector3 dir, float length, float width, float level)
        {
            Vector3 mid = point + dir * (length * 0.5f);
            PushPersist(new Quad
            {
                Mode = ModeStreak, Tex = (byte)FxTex.Streak, Pos = mid, Axis = dir,
                Size = length, Width = width,
                Color = new Color(0.75f, 0.88f, 1f, 0.78f * level), Life = 1f, FadePow = 0f
            });
            PushPersist(new Quad
            {
                Mode = ModeBillboard, Tex = (byte)FxTex.Glow, Pos = point,
                Size = width * 2.6f,
                Color = new Color(0.8f, 0.9f, 1f, 0.65f * level), Life = 1f, FadePow = 0f
            });
        }

        private void PushPersist(Quad q)
        {
            if (_persistNext.Count >= MaxQuads) return;
            q.Age = 0f;
            q.Life = 1f;
            q.FadePow = 0f;
            q.Grow = 1f;
            _persistNext.Add(q);
        }

        private static float Approach(float cur, float target, float dt, float rise, float fall)
        {
            if (target > cur)
            {
                cur += rise * dt;
                return cur > target ? target : cur;
            }
            cur -= fall * dt;
            return cur < target ? target : cur;
        }

        // ------------------------------------------------------------------ 生命周期

        private void Update()
        {
            if (!_initTried) EnsureInit();

            float dt = Time.deltaTime;
            if (dt < 0f) dt = 0f;
            if (dt > 0.1f) dt = 0.1f; // 卡顿 / 暂停回来：不让特效一帧跳完

            for (int i = _count - 1; i >= 0; i--)
            {
                Quad q = _quads[i];
                q.Age += dt;
                if (q.Age >= q.Life)
                {
                    _quads[i] = _quads[--_count];
                    continue;
                }
                if (q.Vel.x != 0f || q.Vel.y != 0f || q.Vel.z != 0f)
                {
                    q.Pos += q.Vel * dt;
                    q.Vel = q.Vel * (1f / (1f + q.Drag * dt));
                }
                if (q.Spin != 0f) q.Rot += q.Spin * dt;
                _quads[i] = q;
            }

            if (_ready)
            {
                Camera cam = Camera.main;
                if (cam == null || (_count == 0 && _persist.Count == 0))
                {
                    if (_renderer.enabled) _renderer.enabled = false;
                }
                else
                {
                    Transform ct = cam.transform;
                    Vector3 camPos = ct.position;
                    Vector3 camRight = ct.right;
                    Vector3 camUp = ct.up;
                    Vector3 camFwd = ct.forward;

                    _verts.Clear();
                    _uvs.Clear();
                    _cols.Clear();
                    _tris.Clear();
                    for (int i = 0; i < _count; i++)
                        AppendQuad(ref _quads[i], camPos, camRight, camUp, camFwd);
                    for (int i = 0; i < _persist.Count; i++)
                    {
                        Quad q = _persist[i];
                        AppendQuad(ref q, camPos, camRight, camUp, camFwd);
                    }

                    _renderer.enabled = true;
                    _mesh.Clear();
                    _mesh.SetVertices(_verts);
                    _mesh.SetUVs(0, _uvs);
                    _mesh.SetColors(_cols);
                    _mesh.SetTriangles(_tris, 0);
                    _mesh.RecalculateBounds();
                }
            }

            // 双缓冲交换：本帧 Sync 写进 _persistNext 的持续型特效，下一帧才画。
            List<Quad> tmp = _persist;
            _persist = _persistNext;
            _persistNext = tmp;
            _persistNext.Clear();
        }

        private void EnsureInit()
        {
            if (_initTried) return;
            _initTried = true;

            Shader shader = Resources.Load<Shader>("FX/StarPawnFxAdditive");
            if (shader == null) shader = Shader.Find("StarPawn/Fx/Additive");
            if (shader == null) shader = Shader.Find("Sprites/Default");
            if (shader == null)
            {
                Debug.LogWarning("[BattleFx] 找不到加色着色器 Resources/FX/StarPawnFxAdditive，瞬时特效停用。");
                return;
            }

            _atlas = FxAtlas.Build();
            _material = new Material(shader);
            _material.mainTexture = _atlas;

            GameObject go = new GameObject("FxMesh");
            go.transform.SetParent(transform, false);
            _filter = go.AddComponent<MeshFilter>();
            _renderer = go.AddComponent<MeshRenderer>();
            _mesh = new Mesh();
            _mesh.MarkDynamic();
            _filter.sharedMesh = _mesh;
            _renderer.sharedMaterial = _material;
            _renderer.enabled = false;
            _ready = true;
        }

        private void OnDestroy()
        {
            if (_mesh != null) Destroy(_mesh);
            if (_material != null) Destroy(_material);
            if (_atlas != null) Destroy(_atlas);
        }

        // ------------------------------------------------------------------ 池与网格构建

        private void Push(Quad q)
        {
            if (q.Life <= 0f) q.Life = 0.01f;
            if (_count < MaxQuads)
            {
                _quads[_count++] = q;
                return;
            }
            _quads[_overwrite] = q;
            _overwrite++;
            if (_overwrite >= MaxQuads) _overwrite = 0;
        }

        private void AppendQuad(ref Quad q, Vector3 camPos, Vector3 camRight, Vector3 camUp, Vector3 camFwd)
        {
            float t = q.Age / q.Life;
            if (t < 0f) t = 0f; else if (t > 1f) t = 1f;
            float fade = 1f - t;
            float alpha = q.Color.a * Mathf.Pow(fade, q.FadePow);
            if (alpha <= 0.002f) return;

            float growT = 1f - fade * fade; // 缓出：先快后慢
            float size = q.Size * (1f + (q.Grow - 1f) * growT);
            float width = q.Width * (1f + (q.Grow - 1f) * growT);

            Vector3 c0, c1, c2, c3;
            if (q.Mode == ModeBeam)
            {
                Vector3 dir = q.End - q.Pos;
                float len = dir.magnitude;
                if (len < 1e-4f) return;
                dir = dir / len;
                Vector3 side = Vector3.Cross(dir, camPos - q.Pos);
                if (side.sqrMagnitude < 1e-8f) side = camRight;
                side = side.normalized * (width * 0.5f);
                c0 = q.Pos - side;
                c1 = q.Pos + side;
                c2 = q.End + side;
                c3 = q.End - side;
            }
            else if (q.Mode == ModeStreak)
            {
                Vector3 dir = q.Axis;
                if (dir.sqrMagnitude < 1e-8f) dir = camFwd; else dir = dir.normalized;
                Vector3 side = Vector3.Cross(dir, camPos - q.Pos);
                if (side.sqrMagnitude < 1e-8f) side = camRight;
                side = side.normalized * (width * 0.5f);
                Vector3 half = dir * (size * 0.5f);
                c0 = q.Pos - half - side;
                c1 = q.Pos + half - side;
                c2 = q.Pos + half + side;
                c3 = q.Pos - half + side;
            }
            else if (q.Mode == ModeRing)
            {
                Vector3 t1, t2;
                if (q.Axis.sqrMagnitude < 1e-8f)
                {
                    t1 = camRight;
                    t2 = camUp;
                }
                else
                {
                    Vector3 n = q.Axis.normalized;
                    t1 = Vector3.Cross(n, camFwd);
                    if (t1.sqrMagnitude < 1e-6f) t1 = camRight;
                    t1 = t1.normalized;
                    t2 = Vector3.Cross(n, t1).normalized;
                }
                float h = size * 0.5f;
                Vector3 ax = t1 * h;
                Vector3 ay = t2 * h;
                c0 = q.Pos - ax - ay;
                c1 = q.Pos + ax - ay;
                c2 = q.Pos + ax + ay;
                c3 = q.Pos - ax + ay;
            }
            else
            {
                float cs = Mathf.Cos(q.Rot);
                float sn = Mathf.Sin(q.Rot);
                float h = size * 0.5f;
                Vector3 ax = (camRight * cs + camUp * sn) * h;
                Vector3 ay = (camUp * cs - camRight * sn) * h;
                c0 = q.Pos - ax - ay;
                c1 = q.Pos + ax - ay;
                c2 = q.Pos + ax + ay;
                c3 = q.Pos - ax + ay;
            }

            float u0, v0, u1, v1;
            FxAtlas.Rect(q.Tex, out u0, out v0, out u1, out v1);

            int b = _verts.Count;
            _verts.Add(c0);
            _verts.Add(c1);
            _verts.Add(c2);
            _verts.Add(c3);
            _uvs.Add(new Vector2(u0, v0));
            _uvs.Add(new Vector2(u1, v0));
            _uvs.Add(new Vector2(u1, v1));
            _uvs.Add(new Vector2(u0, v1));
            Color col = new Color(q.Color.r, q.Color.g, q.Color.b, alpha);
            _cols.Add(col);
            _cols.Add(col);
            _cols.Add(col);
            _cols.Add(col);
            _tris.Add(b);
            _tris.Add(b + 1);
            _tris.Add(b + 2);
            _tris.Add(b);
            _tris.Add(b + 2);
            _tris.Add(b + 3);
        }

        // ------------------------------------------------------------------ 工具

        private float Rand01()
        {
            _seed = _seed * 1664525u + 1013904223u;
            return ((_seed >> 8) & 0xFFFFFF) / 16777216f;
        }

        private Vector3 RandomDir(Vector3 bias, float spread)
        {
            float z = Rand01() * 2f - 1f;
            float a = Rand01() * 6.2831853f;
            float r = Mathf.Sqrt(Mathf.Max(0f, 1f - z * z));
            Vector3 local = new Vector3(r * Mathf.Cos(a), r * Mathf.Sin(a), z);
            if (bias.sqrMagnitude < 1e-6f) return local;

            Vector3 n = bias.normalized;
            Vector3 tx = Mathf.Abs(n.y) < 0.9f
                ? Vector3.Cross(n, Vector3.up).normalized
                : Vector3.Cross(n, Vector3.forward).normalized;
            Vector3 ty = Vector3.Cross(n, tx);
            local = new Vector3(local.x * spread, local.y * spread, local.z < 0f ? -local.z * 0.35f : local.z);
            return (tx * local.x + ty * local.y + n * local.z).normalized;
        }

        private static Color WithAlpha(Color c, float a)
        {
            return new Color(c.r, c.g, c.b, a);
        }

        private static Color Lighten(Color c, float k)
        {
            return new Color(
                c.r + (1f - c.r) * k,
                c.g + (1f - c.g) * k,
                c.b + (1f - c.b) * k,
                c.a);
        }
    }
}
