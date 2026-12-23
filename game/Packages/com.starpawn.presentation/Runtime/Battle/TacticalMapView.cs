using System;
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
        private EntityId _inspectedId;
        private float PanelWidth => Math.Min(280f, Screen.width * 0.34f);
        private int SelectedSquad => Controller != null ? Controller.InputState.CurrentSquadIndex : 0;
        public TacticalMapData Data { get; } = new TacticalMapData();
        private Camera _camera;
        private Material _gridMaterial;
        private float _yaw, _pitch = 25f, _distance = DefaultCameraDistance;
        /// <summary>地图相机焦点（显示单位）。滚轮缩放围绕光标下的地图点平移它。</summary>
        private Vector3 _focus = Vector3.zero;
        private const float MaxFocusOffset = 8f;

        public void Initialize()
        {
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
            Shader shader = Resources.Load<Shader>("StarPawnUnlit");
            if (shader == null) shader = Shader.Find("Unlit/Color");
            if (shader == null) shader = Shader.Find("Sprites/Default");
            if (shader == null)
            {
                Debug.LogWarning("[TacticalMap] 找不到无光照线条着色器，地图线条不可见");
                return null;
            }
            var material = new Material(shader);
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
            _snapshot = snapshot;
            _inspectedId = default;
            _feedback = null;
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
            if (ReferenceEquals(_snapshot, snapshot)) return;
            _snapshot = snapshot;
            Data.Refresh(snapshot);
            if (InspectedContact() == null) _inspectedId = default;
        }

        /// <summary>由技能键入口调用：地图进入一次性航点选择，不需要两次点击拉定位线。</summary>
        public void BeginSkillSelection(UnitKind kind)
        {
            CancelSelection();
            _skillSelection = true;
            _skillKind = kind;
            _selectionSquad = SelectedSquad;
            _savedYaw = _yaw; _savedPitch = _pitch; _savedDistance = _distance;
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
            if ((_skillSelection || _selectionStage != 0) && (_selectionSquad != SelectedSquad || Flagship() == null))
            {
                if (_skillSelection) Controller.CancelSkillSelection();
                else CancelSelection();
            }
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
                if (TryPickWaypoint(Input.mousePosition, out var waypoint))
                {
                    PreviewWaypoint(waypoint.PositionKm, waypoint.Label);
                    return;
                }
                var marker = PickMarker(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
                if (marker != null)
                {
                    _inspectedId = marker.Id;
                    if (marker.IsGhost)
                        PreviewWaypoint(marker.WorldPositionKm, "最后已知位置");
                    return;
                }
                _inspectedId = default;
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

        private bool TryPickWaypoint(Vector3 mouse, out BattlefieldWaypoint waypoint)
        {
            if (Controller.BattleSpec?.Waypoints != null)
                foreach (var point in Controller.BattleSpec.Waypoints)
                {
                    var screen = _camera.WorldToScreenPoint(MapPoint(point.PositionKm));
                    if (screen.z <= 0f || Mathf.Abs(screen.y - mouse.y) > 12f ||
                        mouse.x < screen.x - 10f || mouse.x > screen.x + 88f) continue;
                    waypoint = point;
                    return true;
                }
            waypoint = default;
            return false;
        }

        private void PreviewWaypoint(Vec3 position, string label)
        {
            _savedYaw = _yaw; _savedPitch = _pitch; _savedDistance = _distance;
            _selectionSquad = SelectedSquad;
            _target = position;
            _selectionStage = 2;
            _feedback = "确认导航至「" + label + "」";
        }

        private ShipSnapshot Flagship() => Flagship(SelectedSquad);

        private ShipSnapshot Flagship(int squad)
        {
            if (_snapshot == null || _snapshot.Ships == null) return null;
            foreach (var ship in _snapshot.Ships)
                if (ship.IsAlly && ship.IsAlive && ship.SquadIndex == squad && ship.Role == SquadRole.Flagship)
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
            string title = _skillSelection ? SkillName(_skillKind) + "部署" : (Controller.BattleSpec?.Title ?? "战术地图");
            GUI.Box(new Rect(12f, 12f, width, Screen.height - 24f), title);
            if (_skillSelection)
                GUI.Label(new Rect(width + 30f, 42f, Screen.width - width - 42f, 24f),
                    _selectionStage == 2 ? "确认部署，或重新左键选择航点" :
                    "左键选择自主巡航航点；技能释放后僚机自行接战 / 返航点");
            bool compact = Screen.height < 620;
            float y = 42f;
            for (int squad = 0; squad < 4; squad++)
            {
                if (Flagship(squad) == null) continue;
                if (GUI.Button(new Rect(24f, y, width - 24f, 28f),
                    (squad == SelectedSquad ? "● " : "") + "分队 " + (squad + 1)))
                    Controller.InputState.SelectSquad(squad);
                y += compact ? 28f : 34f;
            }
            var ship = Flagship();
            GUI.Label(new Rect(24f, y + 6f, width - 24f, 24f), "空心 发现 · 实心 有火控 · 虚线 失联");
            DrawContactDetails(InspectedContact(), y + 40f, width);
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
            if ((_skillSelection || _selectionStage != 0) && GUI.Button(new Rect(24f, Screen.height - 48f, width - 24f, 28f), "取消选点"))
            {
                if (_skillSelection) Controller.CancelSkillSelection();
                else CancelSelection();
            }
            if (!string.IsNullOrEmpty(_feedback))
                GUI.Label(new Rect(width + 30f, Screen.height - 36f, Screen.width - width - 42f, 24f), _feedback);
            if (ship != null)
            {
                string nav = ship.NavBlocked ? "受阻，等待绕行" : NavigationLabel(ship);
                if (nav != null) GUI.Label(new Rect(24f, Screen.height - 136f, width - 24f, 24f), "分队导航  " + nav);
                if (ship.HasNavTarget)
                    LabelPoint(MapPoint(new Vec3(ship.NavTargetX, ship.NavTargetY, ship.NavTargetZ)), "◇", Color.white);
            }
            DrawConvoyRoute();
            DrawMarkers(ship);
            if (Controller.BattleSpec?.Waypoints != null)
                foreach (var point in Controller.BattleSpec.Waypoints)
                    LabelPoint(MapPoint(point.PositionKm), "◇ " + point.Label, new Color(0.5f, 0.85f, 0.92f));
            if (_selectionStage == 2) LabelPoint(MapPoint(_target), "＋", Color.white);
            LabelPoint(Vector3.zero, "战场中心", new Color(0.5f, 0.6f, 0.7f));
            LabelPoint(new Vector3(0f, 0f, 10f), "+Z", Color.white);
            LabelPoint(new Vector3(10f, 0f, 0f), "+X", Color.white);
            LabelPoint(new Vector3(0f, 10f, 0f), "+Y", Color.white);
        }

        private static string NavigationLabel(ShipSnapshot ship)
        {
            switch (ship.NavStage)
            {
                case NavStage.Turning: return "转向";
                case NavStage.Cruising: return "航行";
                case NavStage.Braking: return "制动";
                case NavStage.Arrived: return "到达";
                default: return null;
            }
        }

        private void DrawConvoyRoute()
        {
            var route = Data.Route;
            var convoy = Data.Convoy;
            if (route == null || route.Waypoints == null || route.Waypoints.Length < 2) return;

            Color routeColor = new Color(0.42f, 0.86f, 1f, 0.95f);
            for (int i = 0; i < route.Waypoints.Length - 1; i++)
            {
                Vector3 a3 = _camera.WorldToScreenPoint(MapPoint(route.Waypoints[i]));
                Vector3 b3 = _camera.WorldToScreenPoint(MapPoint(route.Waypoints[i + 1]));
                if (a3.z <= 0f || b3.z <= 0f) continue;
                var a = new Vector2(a3.x, Screen.height - a3.y);
                var b = new Vector2(b3.x, Screen.height - b3.y);
                DrawDashedScreenLine(a, b, routeColor, 2f, 16f, 10f);
            }

            Vec3 start = convoy != null ? convoy.StartKm : route.Waypoints[0];
            Vec3 destination = convoy != null ? convoy.DestinationKm : route.Waypoints[route.Waypoints.Length - 1];
            LabelPoint(MapPoint(start), "◎ 护航起点", new Color(0.42f, 1f, 0.62f));
            string destinationLabel = convoy != null && convoy.Arrived ? "◈ 护航终点（已抵达）" : "◈ 护航终点";
            LabelPoint(MapPoint(destination), destinationLabel, new Color(1f, 0.78f, 0.34f));
        }

        private static void DrawDashedScreenLine(Vector2 a, Vector2 b, Color color,
            float width, float dash, float gap)
        {
            Vector2 delta = b - a;
            float length = delta.magnitude;
            if (length < 1e-3f) return;
            Vector2 dir = new Vector2(delta.x / length, delta.y / length);
            float angle = Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg;
            float stride = Mathf.Max(1f, dash + gap);
            Matrix4x4 saved = GUI.matrix;
            for (float start = 0f; start < length; start += stride)
            {
                float dashLength = Mathf.Min(dash, length - start);
                Vector2 p = a + dir * start;
                GUIUtility.RotateAroundPivot(angle, p);
                BattleHud.Paint(new Rect(p.x, p.y - width * 0.5f, dashLength, width), color);
                GUI.matrix = saved;
            }
        }

        private TacticalMapEntry InspectedContact()
        {
            if (!_inspectedId.IsEmpty)
                foreach (var entry in Data.Entries)
                    if (entry.Id == _inspectedId) return entry;
            return null;
        }

        private bool MarkerRect(TacticalMapEntry entry, out Rect rect)
        {
            var screen = _camera.WorldToScreenPoint(MapPoint(entry.WorldPositionKm));
            float size = entry.IsObstacle ? 14f : 25f;
            rect = new Rect(screen.x - size / 2f, Screen.height - screen.y - size / 2f, size, size);
            return screen.z > 0f && rect.x >= PanelWidth + 24f && rect.x + size <= Screen.width &&
                rect.y >= Screen.height * 0.1f && rect.y + size <= Screen.height * 0.92f;
        }

        private TacticalMapEntry PickMarker(float x, float y)
        {
            TacticalMapEntry best = null;
            float bestDistance = float.MaxValue;
            foreach (var entry in Data.Entries)
            {
                if (entry.IsObstacle || !MarkerRect(entry, out var rect)) continue;
                float dx = x - (rect.x + rect.width / 2f), dy = y - (rect.y + rect.height / 2f);
                float distance = dx * dx + dy * dy;
                if (distance <= rect.width * rect.width * 0.25f && distance < bestDistance)
                {
                    best = entry;
                    bestDistance = distance;
                }
            }
            return best;
        }

        private void DrawMarkers(ShipSnapshot flagship)
        {
            if (Controller == null) return;
            BattleIconDisplayContext context = Controller.BuildIconContext(_inspectedId);
            foreach (var entry in Data.Entries)
            {
                if (!MarkerRect(entry, out var rect)) continue;
                if (!Controller.MapIconStyles.TryResolve(entry, context, out var visual)) continue;
                var texture = Controller.Icons.Resolve(visual.IconId, visual.FallbackIconId, visual.Style);
                GUI.color = visual.Tint;
                GUI.DrawTexture(rect, texture);
                GUI.color = Color.white;
                if (visual.DrawSelectionFrame) BattleHud.Frame(rect, new Color(0.45f, 0.85f, 1f), 2f);
                if (visual.DrawLockFrame) BattleHud.Frame(new Rect(rect.x - 4f, rect.y - 4f, rect.width + 8f, rect.height + 8f), Color.white, 1f);
                if (!entry.IsAlly && !entry.IsGhost)
                    BattleHud.DrawChannelBadge(Controller.Icons, rect, visual.Channel, 11f);
            }
        }

        private void DrawContactDetails(TacticalMapEntry entry, float y, float width)
        {
            if (entry == null) return;
            string label = entry.IsAlly ? entry.Id.ToString() : entry.IsGhost ? "失联 · 最后已知位置" : "敌方接触";
            string status = "";
            if (!entry.IsAlly && !entry.IsGhost)
            {
                var check = Controller.CheckLock(Controller.InputState.PlayerShipId, entry.Id);
                status = "\n" + (check.Success ? "可锁定" : BattleHudData.DisabledText(check.Error.Code));
                if (entry.DetectedBy != DetectionChannel.None)
                    status += " · " + (entry.DetectedBy == DetectionChannel.Optical ? "光学" :
                        entry.DetectedBy == DetectionChannel.Thermal ? "热信号" : "电磁");
            }
            GUI.Box(new Rect(24f, y, width - 24f, 68f), label + status);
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
            Destroy(_gridMaterial);
            Destroy(_selectionMaterial);
        }
    }
}
