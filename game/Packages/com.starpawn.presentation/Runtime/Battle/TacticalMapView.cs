using System;
using System.Collections.Generic;
using UnityEngine;
using StarPawn.Combat.Contracts;
using StarPawn.Foundation;
using EntityId = StarPawn.Foundation.EntityId;

namespace StarPawn.Presentation
{
    /// <summary>独立相机与图层上的战术地图。10 显示单位对应当前球面半径。</summary>
    public sealed class TacticalMapView : MonoBehaviour
    {
        public const int MapLayer = 30;
        // 初始构图聚焦战场中央区域，滚轮仍可拉远查看完整战区。
        private const float DefaultCameraDistance = 14f;
        private const float MinCameraDistance = 3f;
        private const float MaxCameraDistance = 140f;
        private const float ZoomExponentPerStep = 0.18f;
        public BattleSceneController Controller;
        private BattleSnapshot _snapshot;
        private readonly TacticalMapSelection _selection = new TacticalMapSelection();
        private int _selectionStage;
        private int _selectionSquad;
        /// <summary>技能选点模式：一次点击选自主巡航航点，不走普通导航的双点击定位线。</summary>
        private bool _skillSelection;
        private UnitKind _skillKind;
        private Vec3 _target;
        private float _savedYaw, _savedPitch, _savedDistance;
        private LineRenderer _selectionLine;
        private Material _selectionMaterial;
        private string _feedback;
        private float PanelWidth => Math.Min(280f, Screen.width * 0.34f);
        private int SelectedSquad => Controller != null ? Controller.InputState.CurrentSquadIndex : 0;
        public TacticalMapData Data { get; } = new TacticalMapData();
        private readonly Dictionary<string, GameObject> _markers = new Dictionary<string, GameObject>();
        private Camera _camera;
        private Material _allyMaterial, _enemyMaterial, _rockMaterial, _gridMaterial, _ghostMaterial;
        private float _yaw, _pitch = 25f, _distance = DefaultCameraDistance;
        /// <summary>地图相机焦点（显示单位）。滚轮缩放围绕光标下的地图点平移它。</summary>
        private Vector3 _focus = Vector3.zero;
        private const float MaxFocusOffset = 8f;

        public void Initialize()
        {
            _allyMaterial = MakeMaterial(new Color(0.25f, 0.65f, 1f));
            _enemyMaterial = MakeMaterial(new Color(1f, 0.3f, 0.25f));
            _ghostMaterial = MakeMaterial(new Color(0.65f, 0.22f, 0.2f));
            _rockMaterial = MakeMaterial(new Color(0.6f, 0.55f, 0.45f));
            _gridMaterial = MakeMaterial(new Color(0.12f, 0.25f, 0.32f));
            var background = new GameObject("MapBackgroundCamera");
            background.transform.SetParent(transform, false);
            var backgroundCamera = background.AddComponent<Camera>();
            backgroundCamera.cullingMask = 0;
            backgroundCamera.depth = -10f;
            backgroundCamera.clearFlags = CameraClearFlags.SolidColor;
            backgroundCamera.backgroundColor = new Color(0.015f, 0.025f, 0.04f);
            var cameraObject = new GameObject("TacticalMapCamera");
            cameraObject.transform.SetParent(transform, false);
            _camera = cameraObject.AddComponent<Camera>();
            _camera.cullingMask = 1 << MapLayer;
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.backgroundColor = new Color(0.015f, 0.025f, 0.04f);
            _camera.nearClipPlane = 0.05f;
            _camera.farClipPlane = 400f;
            _camera.fieldOfView = 60f;
            for (int elevation = -60; elevation <= 60; elevation += 30)
                BuildCircle(elevation, 0f, false, 10f);
            for (int azimuth = 0; azimuth < 180; azimuth += 30)
                BuildCircle(0f, azimuth, true, 10f);
            BuildCircle(0f, 0f, false, 5f);
            _selectionMaterial = MakeMaterial(new Color(1f, 0.2f, 0.15f));
            var selectionObject = new GameObject("MapSelectionLine");
            selectionObject.layer = MapLayer;
            selectionObject.transform.SetParent(transform, false);
            _selectionLine = selectionObject.AddComponent<LineRenderer>();
            _selectionLine.sharedMaterial = _selectionMaterial;
            _selectionLine.useWorldSpace = true;
            _selectionLine.widthMultiplier = 0.04f;
            _selectionLine.positionCount = 2;
            _selectionLine.enabled = false;
            UpdateCamera();
            gameObject.SetActive(false);
        }

        private static Material MakeMaterial(Color color)
        {
            var material = new Material(Shader.Find("Unlit/Color"));
            material.color = color;
            return material;
        }

        private void BuildCircle(float elevation, float azimuth, bool meridian, float radius)
        {
            var go = new GameObject("MapGrid");
            go.layer = MapLayer;
            go.transform.SetParent(transform, false);
            var line = go.AddComponent<LineRenderer>();
            line.sharedMaterial = _gridMaterial;
            line.useWorldSpace = false;
            line.loop = true;
            line.widthMultiplier = 0.015f;
            line.positionCount = 96;
            for (int i = 0; i < 96; i++)
            {
                float angle = i * 360f / 96f;
                var point = meridian
                    ? new MapSphericalPosition(radius, azimuth, angle)
                    : new MapSphericalPosition(radius * (float)Math.Cos(elevation * Math.PI / 180), angle, 0f);
                Vector3 position = SimMath.ToWorld(point.ToOffset());
                if (!meridian) position.y = radius * (float)Math.Sin(elevation * Math.PI / 180);
                line.SetPosition(i, position);
            }
        }

        public void ResetFor(BattleSnapshot snapshot)
        {
            foreach (var marker in _markers.Values) Destroy(marker);
            _markers.Clear();
            CancelSelection();
            Data.Reset(snapshot);
            _yaw = 0f;
            _pitch = 25f;
            _distance = DefaultCameraDistance;
            _focus = Vector3.zero;
            UpdateCamera();
        }

        public void Refresh(BattleSnapshot snapshot)
        {
            _snapshot = snapshot;
            Data.Refresh(snapshot);
            var present = new HashSet<string>();
            foreach (var entry in Data.Entries)
            {
                string key = (entry.IsObstacle ? "rock." : "ship.") + entry.Id;
                present.Add(key);
                if (!_markers.TryGetValue(key, out var marker))
                {
                    marker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                    marker.name = key;
                    marker.layer = MapLayer;
                    marker.transform.SetParent(transform, false);
                    marker.GetComponent<Collider>().enabled = false;
                    marker.GetComponent<MeshRenderer>().sharedMaterial = entry.IsObstacle
                        ? _rockMaterial : entry.IsAlly ? _allyMaterial
                        : entry.IsGhost ? _ghostMaterial : _enemyMaterial;
                    _markers.Add(key, marker);
                }
                marker.transform.position = SimMath.ToWorld(entry.WorldPositionKm - Data.OriginKm) *
                    (10f / Data.DisplayRadiusKm);
                float size = entry.IsObstacle ? Math.Max(0.055f, entry.RadiusKm * 20f / Data.DisplayRadiusKm)
                    : entry.IsGhost ? 0.12f : 0.18f;
                if (!entry.IsObstacle && IsSelected(entry.Id)) size *= 1.6f;
                marker.transform.localScale = Vector3.one * size;
            }
            var removed = new List<string>();
            foreach (var key in _markers.Keys) if (!present.Contains(key)) removed.Add(key);
            foreach (var key in removed)
            {
                Destroy(_markers[key]);
                _markers.Remove(key);
            }
        }

        /// <summary>由技能键入口调用：地图进入一次性航点选择，不需要两次点击拉定位线。</summary>
        public void BeginSkillSelection(UnitKind kind)
        {
            CancelSelection();
            _skillSelection = true;
            _skillKind = kind;
            _selectionStage = 0;
            _feedback = "左键选择" + SkillName(kind) + "自主巡航航点，然后确认部署";
        }

        private static string SkillName(UnitKind kind)
            => kind == UnitKind.Wingman ? "僚机" : kind == UnitKind.PatrolCraft ? "巡逻舰" : "技能单位";

        public void CancelSelection()
        {
            _skillSelection = false;
            _skillKind = UnitKind.Core;
            if (_selectionStage != 0)
            {
                _yaw = _savedYaw; _pitch = _savedPitch; _distance = _savedDistance;
                UpdateCamera();
            }
            _selectionStage = 0;
            if (_selectionLine != null) _selectionLine.enabled = false;
        }

        public void HandleInput()
        {
            if (_selectionStage != 0 && (_selectionSquad != SelectedSquad || Flagship() == null))
                CancelSelection();
            if (Input.GetMouseButton(1) && _selectionStage != 1)
            {
                _yaw = (_yaw + Input.GetAxis("Mouse X") * 3f) % 360f;
                _pitch = Mathf.Clamp(_pitch - Input.GetAxis("Mouse Y") * 3f, -85f, 85f);
            }
            // 比例缩放让近景和全局观察都能按相近的相对幅度调整；
            // 缩放前后各取一次光标下的地图平面点，把差值补到焦点上，锚点就不会跑。
            float scroll = Input.mouseScrollDelta.y;
            if (Mathf.Abs(scroll) > 1e-5f)
            {
                bool hadAnchor = TryMapPlanePoint(Input.mousePosition, out Vector3 before);
                float scaled = Mathf.Clamp(_distance * (float)Math.Exp(-scroll * ZoomExponentPerStep),
                    MinCameraDistance, MaxCameraDistance);
                if (Mathf.Abs(scaled - _distance) > 1e-6f)
                {
                    _distance = scaled;
                    UpdateCamera();
                    if (hadAnchor && TryMapPlanePoint(Input.mousePosition, out Vector3 after))
                    {
                        _focus = FocusForAnchor(_focus, before, after);
                        UpdateCamera();
                    }
                }
            }
            UpdateCamera();
            if (!Input.GetMouseButtonDown(0) || Input.mousePosition.x < PanelWidth + 24f ||
                Input.mousePosition.y < 52f || Input.mousePosition.y > Screen.height - 64f) return;
            if (Flagship() == null) { _feedback = "所选分队没有存活主舰"; return; }
            Ray ray = _camera.ScreenPointToRay(Input.mousePosition);
            Vec3 origin = Data.OriginKm + new Vec3(ray.origin.x, ray.origin.y, ray.origin.z) * (Data.DisplayRadiusKm / 10f);
            Vec3 direction = new Vec3(ray.direction.x, ray.direction.y, ray.direction.z);
            if (_skillSelection)
            {
                if (!TryMapPlanePoint(Input.mousePosition, out Vector3 planePoint))
                {
                    _feedback = "当前视角无法在地图平面选点，请调整视角后重试";
                    return;
                }
                _target = Data.OriginKm + new Vec3(planePoint.x, planePoint.y, planePoint.z) *
                    (Data.DisplayRadiusKm / 10f);
                _selectionStage = 2;
                _feedback = null;
                return;
            }
            if (_selectionStage == 0)
            {
                if (!_selection.Begin(origin, direction, Data.OriginKm, Data.DisplayRadiusKm))
                { _feedback = "选点超出战场范围"; return; }
                _savedYaw = _yaw; _savedPitch = _pitch; _savedDistance = _distance;
                // 第二视角需要容纳整条球内红线，确认或取消后恢复先前观察距离。
                _distance = Math.Max(_distance, 24f);
                _selectionSquad = SelectedSquad;
                _selectionStage = 1;
                _selectionLine.enabled = true;
                _selectionLine.SetPosition(0, MapPoint(_selection.Start));
                _selectionLine.SetPosition(1, MapPoint(_selection.Start + _selection.Direction * _selection.Length));
                Vec3 side = Vec3.Cross(direction, Vec3.Up);
                if (side.Length < 1e-4f) side = Vec3.Cross(direction, new Vec3(1f, 0f, 0f));
                side = side.Normalized;
                _yaw = (float)(Math.Atan2(side.X, side.Z) * 180.0 / Math.PI);
                _pitch = -(float)(Math.Asin(side.Y) * 180.0 / Math.PI);
                UpdateCamera();
                _feedback = null;
            }
            else if (_selectionStage == 1)
            {
                if (!_selection.ClosestPoint(origin, direction, out Vec3 target)) return;
                Vector3 screen = _camera.WorldToScreenPoint(MapPoint(target));
                float dx = screen.x - Input.mousePosition.x, dy = screen.y - Input.mousePosition.y;
                if (screen.z <= 0f || dx * dx + dy * dy > 225f)
                { _feedback = "目标偏离定位线"; return; }
                _target = target;
                _selectionStage = 2;
                _feedback = null;
            }
        }

        private Vector3 MapPoint(Vec3 world) => SimMath.ToWorld(world - Data.OriginKm) * (10f / Data.DisplayRadiusKm);

        private ShipSnapshot Flagship()
        {
            if (_snapshot == null || _snapshot.Ships == null) return null;
            foreach (var ship in _snapshot.Ships)
                if (ship.IsAlly && ship.IsAlive && ship.SquadIndex == SelectedSquad && ship.Role == SquadRole.Flagship)
                    return ship;
            return null;
        }

        private bool IsSelected(EntityId id)
        {
            ShipSnapshot ship = Flagship();
            return ship != null && ship.ShipId == id;
        }

        /// <summary>焦点补偿：把缩放后跑掉的锚点差补回去，并限制在地图显示球内。</summary>
        public static Vector3 FocusForAnchor(Vector3 focus, Vector3 before, Vector3 after)
        {
            Vector3 moved = focus + (before - after);
            if (moved.sqrMagnitude > MaxFocusOffset * MaxFocusOffset)
                moved = moved.normalized * MaxFocusOffset;
            return moved;
        }

        /// <summary>屏幕点映射到地图平面 y=0；俯视时射线可能与平面平行，返回 false。</summary>
        private bool TryMapPlanePoint(Vector3 screen, out Vector3 point)
        {
            Ray ray = _camera.ScreenPointToRay(screen);
            if (Mathf.Abs(ray.direction.y) < 1e-5f)
            {
                point = Vector3.zero;
                return false;
            }
            float t = -ray.origin.y / ray.direction.y;
            if (t <= 0f)
            {
                point = Vector3.zero;
                return false;
            }
            point = ray.origin + ray.direction * t;
            return true;
        }

        private void UpdateCamera()
        {
            float left = (PanelWidth + 24f) / Math.Max(1, Screen.width);
            _camera.rect = new Rect(left, 0.08f, 1f - left, 0.82f);
            Quaternion rotation = Quaternion.Euler(_pitch, _yaw, 0f);
            _camera.transform.position = _focus - (rotation * Vector3.forward) * _distance;
            _camera.transform.rotation = rotation;
        }

        private void OnGUI()
        {
            float width = PanelWidth;
            string title = _skillSelection ? "战术地图 - " + SkillName(_skillKind) + "部署" : "战术地图";
            GUI.Box(new Rect(12f, 12f, width, Screen.height - 24f), title);
            if (_skillSelection)
                GUI.Label(new Rect(width + 30f, 42f, Screen.width - width - 42f, 24f),
                    _selectionStage == 2 ? "确认部署，或重新左键选择航点" :
                    "左键选择自主巡航航点；技能释放后僚机自行接战 / 返航点");
            bool compact = Screen.height < 620;
            float y = 42f;
            for (int squad = 0; squad < 4; squad++)
            {
                if (GUI.Button(new Rect(24f, y, width - 24f, 28f),
                    (squad == SelectedSquad ? "● " : "") + "分队 " + (squad + 1)))
                    Controller.InputState.SelectSquad(squad);
                y += compact ? 28f : 34f;
            }
            var ship = Flagship();
            if (_selectionStage == 2)
            {
                string confirmLabel = _skillSelection
                    ? "确认部署" + SkillName(_skillKind)
                    : "确认导航";
                if (GUI.Button(new Rect(24f, Screen.height - 82f, width - 24f, 28f), confirmLabel))
                {
                    CommandResult result = _skillSelection
                        ? Controller.DeploySkillUnit(_target)
                        : Controller.NavigateSelectedSquad(_target);
                    _feedback = result.Success
                        ? (_skillSelection ? "技能已部署，僚机将自主行动" : "导航指令已提交")
                        : result.Error.ToString();
                    if (result.Success)
                    {
                        if (_skillSelection) Controller.CancelSkillSelection();
                        else CancelSelection();
                    }
                }
            }
            if (_selectionStage != 0 && GUI.Button(new Rect(24f, Screen.height - 48f, width - 24f, 28f), "取消选点"))
            {
                if (_skillSelection) Controller.CancelSkillSelection();
                else CancelSelection();
            }
            if (!string.IsNullOrEmpty(_feedback))
                GUI.Label(new Rect(width + 30f, Screen.height - 36f, Screen.width - width - 42f, 24f), _feedback);
            if (ship != null)
            {
                if (ship.HasNavTarget)
                    LabelPoint(MapPoint(new Vec3(ship.NavTargetX, ship.NavTargetY, ship.NavTargetZ)), "◇", Color.white);
            }
            if (_selectionStage == 2) LabelPoint(MapPoint(_target), "＋", Color.white);
            LabelPoint(Vector3.zero, "战场中心", new Color(0.5f, 0.6f, 0.7f));
            LabelPoint(new Vector3(0f, 0f, 10f), "+Z", Color.white);
            LabelPoint(new Vector3(10f, 0f, 0f), "+X", Color.white);
            LabelPoint(new Vector3(0f, 10f, 0f), "+Y", Color.white);
        }

        private void LabelPoint(Vector3 point, string label, Color color)
        {
            Vector3 screen = _camera.WorldToScreenPoint(point);
            if (screen.z <= 0f || screen.x < PanelWidth + 24f || screen.x > Screen.width ||
                screen.y < 48f || screen.y > Screen.height - 72f) return;
            GUI.color = color;
            float x = Mathf.Clamp(screen.x + 8f, PanelWidth + 24f, Screen.width - 130f);
            float y = Mathf.Clamp(Screen.height - screen.y - 10f, 76f, Screen.height - 60f);
            GUI.Label(new Rect(x, y, 125f, 24f), label);
            GUI.color = Color.white;
        }

        private void OnDestroy()
        {
            Destroy(_allyMaterial);
            Destroy(_enemyMaterial);
            Destroy(_rockMaterial);
            Destroy(_gridMaterial);
            Destroy(_selectionMaterial);
        }
    }
}
