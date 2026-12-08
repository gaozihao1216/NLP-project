// 舰船占位视觉（灰盒）：Box 本体 + 舰首标 + 逐炮座视觉炮塔。
//
// 尺寸口径：主舰是细长长方体，本体 Box 取 1.8×1.6×8.1（宽×高×长，1 单位 = 1 km）。
// 长轴 8.1 km 与 Fleet.FlagshipAxisLengthKm 一致，分组站位按它等分；护航舰取 1/5 尺度。
// 以后换 Blender 舰模只替换 Build() 里的实体，Sync() 的快照驱动逻辑不变。
//
// 炮塔方向：TurretSnapshot.AimLocalDir 是舰体坐标单位向量，视觉炮塔是舰体子物体，
// 直接设 localRotation 即可，舰体转头时炮塔自动跟随（契约注释明确要求这样做）。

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
        private bool _hasPosition;
        private readonly List<Transform> _turrets = new List<Transform>();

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
            _visualScale = s.Role == SquadRole.Flagship ? 1f : 0.2f;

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

            if (_body != null)
            {
                Renderer r = _body.GetComponent<MeshRenderer>();
                if (r != null)
                {
                    // 血量越低越暗，挨打反馈不用等特效。
                    r.material.color = Color.Lerp(Color.black, _baseColor, 0.35f + 0.65f * Mathf.Clamp01(s.Health01));
                }
            }

            SyncTurrets(s);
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

        private void SyncTurrets(ShipSnapshot s)
        {
            TurretSnapshot[] turrets = s.Turrets;
            if (turrets == null) return;

            if (_turrets.Count != turrets.Length)
            {
                foreach (Transform t in _turrets)
                {
                    if (t != null) Destroy(t.gameObject);
                }
                _turrets.Clear();
                for (int i = 0; i < turrets.Length; i++)
                {
                    GameObject gun = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    gun.name = "Turret." + turrets[i].TurretId;
                    gun.layer = gameObject.layer;
                    gun.transform.SetParent(transform, false);
                    gun.transform.localScale = new Vector3(0.3f, 0.3f, 0.96f) * _visualScale;
                    SetColor(gun, new Color(0.32f, 0.34f, 0.38f));
                    DisableCollider(gun);
                    _turrets.Add(gun.transform);
                }
            }

            for (int i = 0; i < turrets.Length && i < _turrets.Count; i++)
            {
                Transform t = _turrets[i];
                t.localPosition = SimMath.ToWorld(turrets[i].MountLocal);
                Vector3 dir = SimMath.ToWorldDir(turrets[i].AimLocalDir);
                if (dir.sqrMagnitude > 1e-8f)
                {
                    t.localRotation = Quaternion.FromToRotation(Vector3.forward, dir.normalized);
                }
                // 装填中的炮管压暗，玩家不用读 HUD 也能看出哪门炮好了。
                Renderer r = t.GetComponent<MeshRenderer>();
                if (r != null)
                {
                    float ready = turrets[i].Loaded ? 1f : 0.45f + 0.55f * Mathf.Clamp01(turrets[i].Reload01);
                    r.material.color = new Color(0.32f * ready, 0.34f * ready, 0.38f * ready);
                }
            }
        }

        private static Color PickColor(ShipSnapshot s)
        {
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
