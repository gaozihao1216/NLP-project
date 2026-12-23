// 舰船视觉：优先实例化战斗舰模 Prefab；找不到 Prefab 时退回灰盒（Box 本体 + 舰首标）。
//
// 尺寸口径：主舰长轴 8.1 km，与 Fleet.FlagshipAxisLengthKm 一致，分组站位按它等分；护航舰取 1/5 尺度。
// 灰盒本体 Box 取 1.8×1.6×8.1（宽×高×长，1 单位 = 1 km）。Prefab 走同一坐标约定：舰首 +Z、上 +Y、宽 X。
// Sync() 的快照驱动逻辑对 Prefab / 灰盒通用，换模只影响 Build() 里创建的实体。
//
// Prefab 注入三条路（按优先级）：① SetModelPrefabFor(definitionId, prefab) 按舰型显式给；
// ② SetModelPrefab(prefab) 全局兜底；③ Resources.Load 自动取——G 级巡洋舰(ship.g_cruiser)用
// "Battle/Cruiser"（双尖臂+梯形凹口小舰），D 级驱逐舰(ship.d_destroyer)用 "Battle/Destroyer"，
// 僚机/临时小舰(ship.u_*)用 "Battle/Wingman"（宽翼战机），A 级巡逻舰(ship.a_patrol)用
// "Battle/Escort"（护航舰），其余舰用 "Battle/Battleship_Flagship"。
// 零场景启动没有 Inspector 可挂引用，都拿不到才用灰盒。舰型判定只看 DefinitionId，
// 不能看 SquadRole：本关四艘舰的 role 全是 Flagship。
//
// 炮塔不做独立视觉：舰模自带炮口细节，逐座炮状态由 HUD 文字/图标表达，不画可转的炮塔模型。

using System.Collections.Generic;
using UnityEngine;
using StarPawn.Combat.Contracts;
using StarPawn.Fleet.Contracts;
using StarPawn.Foundation;
using EntityId = StarPawn.Foundation.EntityId;
using SquadRole = StarPawn.Combat.Contracts.SquadRole;

namespace StarPawn.Presentation
{
    public class ShipView : MonoBehaviour
    {
        public EntityId ShipId { get; private set; }
        public bool IsAliveMark { get; private set; }

        // 运行时灰盒专用层，仅供主相机在瞄准镜中剔除当前自舰。
        public const int ScopeHiddenLayer = 31;

        /// <summary>主舰细长长方体：宽×高×长，长轴 8.1 km 与 Fleet.FlagshipAxisLengthKm 一致。</summary>
        public static readonly Vector3 FlagshipBodyScale = new Vector3(1.8f, 1.6f, 8.1f);
        /// <summary>护航舰沿用同一外形，按主舰 1/5 缩放。</summary>
        public static readonly Vector3 EscortBodyScale = FlagshipBodyScale * 0.2f;

        /// <summary>零场景启动时自动加载的旗舰 Prefab 资源路径（Resources 下，不带扩展名）。</summary>
        public const string FlagshipPrefabResource = "Battle/Battleship_Flagship";
        /// <summary>G 级巡洋舰的专用 Prefab 路径（双尖臂+梯形凹口，1.55×1.75×6.0）。</summary>
        public const string CruiserPrefabResource = "Battle/Cruiser";
        /// <summary>该内容 ID 用巡洋舰 Prefab。关卡里玩家旗舰 ship.g_cruiser 即此舰型。</summary>
        public const string CruiserDefinitionId = "ship.g_cruiser";
        /// <summary>D 级驱逐舰的专用 Prefab 路径（宽楔尖首，1.0×1.5×4.5）。</summary>
        public const string DestroyerPrefabResource = "Battle/Destroyer";
        /// <summary>该内容 ID 用驱逐舰 Prefab。关卡里友军 ship.flag.recon 即此舰型。</summary>
        public const string DestroyerDefinitionId = "ship.d_destroyer";
        /// <summary>僚机/临时小舰的专用 Prefab 路径（宽翼战机，整舰 4.0×0.7×3.2，运行时 ×0.2）。</summary>
        public const string WingmanPrefabResource = "Battle/Wingman";
        /// <summary>A 级护航舰/巡逻艇的专用 Prefab 路径（0.8775×0.25×1.1948，尺寸原样）。</summary>
        public const string EscortPrefabResource = "Battle/Escort";
        /// <summary>该内容 ID 用护航舰 Prefab。关卡里两艘敌巡逻舰 ship.a_patrol 即此舰型。</summary>
        public const string EscortDefinitionId = "ship.a_patrol";

        private static GameObject _modelPrefab;
        private static bool _prefabResolved;
        private static readonly Dictionary<string, GameObject> _modelPrefabsById =
            new Dictionary<string, GameObject>();

        /// <summary>由 Bootstrap/场景显式注入全局舰模 Prefab；传 null 恢复自动探测。</summary>
        public static void SetModelPrefab(GameObject prefab)
        {
            _modelPrefab = prefab;
            _prefabResolved = prefab != null;
            if (prefab == null) _modelPrefabsById.Clear(); // 恢复纯自动探测
        }

        /// <summary>按内容 ID 注入舰型专用 Prefab；传 null 移除该舰型的覆盖。</summary>
        public static void SetModelPrefabFor(string definitionId, GameObject prefab)
        {
            if (string.IsNullOrEmpty(definitionId)) return;
            if (prefab == null) _modelPrefabsById.Remove(definitionId);
            else _modelPrefabsById[definitionId] = prefab;
        }

        /// <summary>按内容 ID 选出自动加载的 Prefab 资源路径（纯函数，无 Unity 依赖，供测试钉住映射）。</summary>
        public static string PrefabResourceFor(string definitionId)
        {
            // 僚机/临时小舰（ship.u_*）统一用宽翼战机 Prefab；它们 role 是 Scout/Carrier，
            // ShipView 会按 0.2 缩放，与整舰 4.0×0.7×3.2 配套。
            if (definitionId != null && definitionId.StartsWith("ship.u_", System.StringComparison.Ordinal))
                return WingmanPrefabResource;
            if (definitionId == CruiserDefinitionId) return CruiserPrefabResource;
            if (definitionId == DestroyerDefinitionId) return DestroyerPrefabResource;
            if (definitionId == EscortDefinitionId) return EscortPrefabResource;
            return FlagshipPrefabResource;
        }

        private static GameObject ResolveModelPrefab(string definitionId)
        {
            // ① 按 ID 显式注入优先
            if (!string.IsNullOrEmpty(definitionId) && _modelPrefabsById.TryGetValue(definitionId, out GameObject byId))
                return byId;
            // ② 全局显式注入
            if (_prefabResolved) return _modelPrefab;
            // ③ 自动探测：按舰型取不同默认 Prefab
            string resource = PrefabResourceFor(definitionId);
            GameObject loaded = Resources.Load<GameObject>(resource);
            if (loaded == null && resource != FlagshipPrefabResource)
                loaded = Resources.Load<GameObject>(FlagshipPrefabResource); // 专用 Prefab 缺失时退回旗舰
            return loaded;
        }

        private bool _scopeHidden;

        public Vector3 ScopePosition => transform.position +
            transform.rotation * new Vector3(0f, FlagshipBodyScale.y * 0.45f, FlagshipBodyScale.z * 0.32f);

        public void SetScopeHidden(bool hidden)
        {
            if (_scopeHidden == hidden) return;
            _scopeHidden = hidden;
            int layer = hidden ? ScopeHiddenLayer : 0;
            foreach (Transform part in GetComponentsInChildren<Transform>(true))
                part.gameObject.layer = layer;
        }

        private float _visualScale = 1f;
        private Color _baseColor;
        private Transform _body;
        private bool _usesModel;
        private bool _hasPosition;

        // 视觉包络（舰体坐标 km）：引擎尾焰 / RCS 喷口 / 蓄力炮口的落点都从这里取，Prefab 与灰盒通用。
        // Build 时舰体位于原点且无旋转（GetOrCreateShip 刚创建），世界包围盒即舰体坐标。
        public Color AccentColor => _baseColor;
        public Vector3 TailLocal { get; private set; }
        public Vector3 NoseLocal { get; private set; }
        public Vector3 BodyCenterLocal { get; private set; }
        public float EngineSpan { get; private set; }
        public float BodyHalfWidth { get; private set; }
        public float BodyHalfHeight { get; private set; }
        public float VisualLength { get; private set; }

        // 模型挂点（HP_Engine_Main_L/R、HP_Muzzle_Fore_L/R）是建模侧定的真实喷口/炮口位置，
        // 有挂点时尾焰从挂点出；灰盒或旧 Prefab 没挂点时退回包围盒推算。
        public bool UsesModelAnchors { get; private set; }
        public Vector3 EngineLocalL { get; private set; }
        public Vector3 EngineLocalR { get; private set; }
        public Vector3 RetroLocalL { get; private set; }
        public Vector3 RetroLocalR { get; private set; }
        public float EngineSpacing { get; private set; }

        private Transform FindAnchor(string baseName)
        {
            Transform[] all = GetComponentsInChildren<Transform>(true);
            string prefixed = "HP_" + baseName;
            for (int i = 0; i < all.Length; i++)
            {
                string n = all[i].name;
                if (n == prefixed || n == baseName) return all[i];
            }
            return null;
        }

        private void ComputeVisualGeometry()
        {
            Renderer[] rs = GetComponentsInChildren<Renderer>(true);
            bool has = false;
            Bounds b = new Bounds(Vector3.zero, FlagshipBodyScale * _visualScale);
            for (int i = 0; i < rs.Length; i++)
            {
                if (rs[i] == null) continue;
                Bounds rb = rs[i].bounds;
                if (!has) { b = rb; has = true; }
                else b.Encapsulate(rb);
            }
            Vector3 size = b.size;
            Vector3 center = b.center;
            VisualLength = Mathf.Max(0.05f, size.z);
            BodyHalfWidth = Mathf.Max(0.01f, size.x * 0.5f);
            BodyHalfHeight = Mathf.Max(0.01f, size.y * 0.5f);
            BodyCenterLocal = center;
            TailLocal = new Vector3(center.x, center.y, b.min.z + size.z * 0.02f);
            NoseLocal = new Vector3(center.x, center.y, b.max.z - size.z * 0.02f);
            EngineSpan = Mathf.Max(0.01f, size.x * 0.22f);

            // Build 时本组件在原点、无旋转且模型根局部缩放已设好，InverseTransformPoint 即舰体坐标。
            Transform el = FindAnchor("Engine_Main_L");
            Transform er = FindAnchor("Engine_Main_R");
            if (el != null && er != null)
            {
                EngineLocalL = transform.InverseTransformPoint(el.position);
                EngineLocalR = transform.InverseTransformPoint(er.position);
                EngineSpacing = Mathf.Max(0.05f, Vector3.Distance(EngineLocalL, EngineLocalR));
                UsesModelAnchors = true;
            }
            else
            {
                EngineLocalL = TailLocal + new Vector3(-EngineSpan, 0f, 0f);
                EngineLocalR = TailLocal + new Vector3(EngineSpan, 0f, 0f);
                EngineSpacing = Mathf.Max(0.05f, EngineSpan * 2f);
                UsesModelAnchors = false;
            }

            Transform ml = FindAnchor("Muzzle_Fore_L");
            Transform mr = FindAnchor("Muzzle_Fore_R");
            if (ml != null && mr != null)
            {
                RetroLocalL = transform.InverseTransformPoint(ml.position);
                RetroLocalR = transform.InverseTransformPoint(mr.position);
            }
            else
            {
                RetroLocalL = NoseLocal + new Vector3(-EngineSpan * 0.7f, 0f, 0f);
                RetroLocalR = NoseLocal + new Vector3(EngineSpan * 0.7f, 0f, 0f);
            }
        }

        // 护航舰换位过渡：局部坐标（主舰共动系）三阶段插值，2.5 s 后回到跟随快照。
        private bool _slotActive;
        private float _slotElapsed;
        private float _slotDuration = 2.5f;
        private Vector3 _slotFrom;
        private Vector3 _slotTo;

        public void Build(ShipSnapshot s)
        {
            ShipId = s.ShipId;
            gameObject.name = "Ship." + s.ShipId;
            _baseColor = PickColor(s);
            _visualScale = s.UnitKind == UnitKind.Transport ? 1f
                : s.Role == SquadRole.Flagship ? 1f : 0.2f;

            string definitionId = s.DefinitionId.ToString();
            GameObject modelPrefab = ResolveModelPrefab(definitionId);
            if (modelPrefab != null)
            {
                _usesModel = true;
                // Prefab 已按各自尺寸导出、舰首 +Z、上 +Y，直接实例化即可。
                // 旗舰(战列舰) 1.6×1.8×8.1、巡洋舰 1.55×1.75×6.0、驱逐舰 1.0×1.5×4.5、
                // 僚机 4.0×0.7×3.2（翼展×厚×长，运行时 ×0.2）、护航舰 0.8775×0.25×1.1948（尺寸原样）。
                GameObject model = Instantiate(modelPrefab, transform, false);
                model.name = "Body";
                model.transform.localScale = Vector3.one * _visualScale;
                _body = model.transform;
                foreach (Collider c in model.GetComponentsInChildren<Collider>(true)) c.enabled = false;
                ComputeVisualGeometry();
                return; // 模型自带炮塔/舰首细节，不再叠加灰盒舰首标
            }

            // 灰盒备选：Box 本体 + 舰首标。
            GameObject body = GameObject.CreatePrimitive(PrimitiveType.Cube);
            body.name = "Body";
            body.transform.SetParent(transform, false);
            body.transform.localScale = FlagshipBodyScale * _visualScale;
            DisableCollider(body);
            _body = body.transform;

            // 舰首标：贴在 +Z 前端的细长条。没有模型时它是唯一能读出舰首方向的线索。
            GameObject nose = GameObject.CreatePrimitive(PrimitiveType.Cube);
            nose.name = "NoseMark";
            nose.transform.SetParent(transform, false);
            nose.transform.localPosition = new Vector3(0f, 0f, FlagshipBodyScale.z * 0.52f) * _visualScale;
            nose.transform.localScale = new Vector3(0.3f, 0.3f, 0.9f) * _visualScale;
            SetColor(nose, new Color(1f, 0.85f, 0.3f));
            DisableCollider(nose);
            ComputeVisualGeometry();
        }

        /// <summary>开始一次换位过渡。坐标来自 Fleet 的换位计划，属于主舰共动系。</summary>
        public void BeginSlotTransition(FleetSlotOffset from, FleetSlotOffset to, float seconds)
        {
            _slotFrom = new Vector3(from.X, from.Y, from.Z);
            _slotTo = new Vector3(to.X, to.Y, to.Z);
            _slotDuration = Mathf.Max(0.01f, seconds);
            _slotElapsed = 0f;
            _slotActive = true;
        }

        /// <summary>是否正在播放换位过渡。</summary>
        public bool HasSlotTransition => _slotActive;

        /// <summary>按 0..1 采样过渡路径，供测试与 HUD 预览使用。</summary>
        public Vector3 SampleSlotPath(float t) => SlotPath(Mathf.Clamp01(t));

        /// <summary>兼容旧调用：没有主舰姿态时不做换位过渡。</summary>
        public void Sync(ShipSnapshot s) => Sync(s, null);

        public void Sync(ShipSnapshot s, ShipSnapshot flagship)
        {
            ShipId = s.ShipId;
            IsAliveMark = s.IsAlive;
            if (!s.IsAlive)
            {
                gameObject.SetActive(false);
                return;
            }
            gameObject.SetActive(true);

            Vector3 position = SimMath.ToWorld(s.X, s.Y, s.Z);
            if (_slotActive && flagship != null)
            {
                float t = Mathf.Clamp01(_slotElapsed / _slotDuration);
                Vector3 flagPos = SimMath.ToWorld(flagship.X, flagship.Y, flagship.Z);
                Quaternion flagRot = Quaternion.Euler(flagship.Pitch, flagship.Yaw, flagship.Roll);
                // 过渡期用主舰共动系的路径点替代快照位置；结束时正好落在目标槽位。
                position = flagPos + flagRot * SlotPath(t);
                _slotElapsed += Time.deltaTime;
                if (_slotElapsed >= _slotDuration) _slotActive = false;
            }
            // 平滑固定步长快照，首帧直接落位，避免从原点飞入。
            transform.position = _hasPosition
                ? Vector3.Lerp(transform.position, position, Mathf.Clamp01(Time.deltaTime * 15f))
                : position;
            _hasPosition = true;
            transform.rotation = Quaternion.Euler(s.Pitch, s.Yaw, s.Roll);

            if (_body != null && !_usesModel)
            {
                // 只有灰盒按血量染色。Prefab 用贴图材质，改 color 会破坏 PBR 观感，受击反馈交给 BattleFx。
                Renderer r = _body.GetComponent<MeshRenderer>();
                if (r != null)
                {
                    // 血量越低越暗，挨打反馈不用等特效。
                    r.material.color = Color.Lerp(Color.black, _baseColor, 0.35f + 0.65f * Mathf.Clamp01(s.Health01));
                }
            }
        }

        /// <summary>换位过渡的固定平移速度（km/s）。</summary>
        public const float FormationTransitionSpeedKps = 6f;
        public const float MinFormationTransitionSeconds = 0.3f;
        public const float MaxFormationTransitionSeconds = 2.5f;

        /// <summary>按两点距离算过渡时长；组内微调短、跨档位或整组搬迁长。</summary>
        public static float TransitionSecondsFor(FleetSlotOffset from, FleetSlotOffset to)
        {
            float distance = Vector3.Distance(new Vector3(from.X, from.Y, from.Z),
                new Vector3(to.X, to.Y, to.Z));
            return Mathf.Clamp(distance / FormationTransitionSpeedKps,
                MinFormationTransitionSeconds, MaxFormationTransitionSeconds);
        }

        /// <summary>直线平移：确定终点后按固定速度过去，没有外扩折返。</summary>
        private Vector3 SlotPath(float t) => Vector3.Lerp(_slotFrom, _slotTo, Mathf.Clamp01(t));

        private static Color PickColor(ShipSnapshot s)
        {
            if (s.IsAlly && s.UnitKind == UnitKind.Transport) return new Color(1f, 0.76f, 0.3f); // 运输舰：琥珀
            if (s.IsAlly && s.Role == SquadRole.Flagship) return new Color(0.25f, 0.55f, 1f);   // 玩家旗舰：蓝
            if (s.IsAlly) return new Color(0.3f, 0.8f, 0.45f);                                  // 友军：绿
            return new Color(0.9f, 0.28f, 0.24f);                                               // 敌舰：红
        }

        private static void SetColor(GameObject go, Color c)
        {
            MeshRenderer r = go.GetComponent<MeshRenderer>();
            if (r != null) r.material.color = c;
        }

        private static void DisableCollider(GameObject go)
        {
            Collider col = go.GetComponent<Collider>();
            if (col != null) col.enabled = false;
        }
    }
}