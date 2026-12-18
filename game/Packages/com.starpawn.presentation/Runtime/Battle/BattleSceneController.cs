// 战斗场景总控：把 Bootstrap 装配出的 CampaignFacade 接进 Unity 的帧循环。
//
//   FixedUpdate（1/30s，与仿真 FixedStep 一致）：提交输入 → StepBattle → 读快照 → 排空事件
//   Update：View 同步、追舰相机、胜负检测与结算
//
// 组合根在 Assets/Game/Bootstrap/BattleDemoLauncher.cs（Bootstrap 组装件）——
// 它调用 GameBootstrap.Create() 后通过 Launch() 把门面交进来；
// Presentation 不引用 Bootstrap（Bootstrap 已反向引用本包，再引会成环）。

using System;
using System.Collections.Generic;
using UnityEngine;
using StarPawn.Application;
using StarPawn.Combat.Contracts;
using StarPawn.Economy.Contracts;
using StarPawn.Fleet.Contracts;
using StarPawn.Foundation;
using StarPawn.Narrative.Contracts;
using StarPawn.Navigation.Contracts;
using EntityId = StarPawn.Foundation.EntityId;

namespace StarPawn.Presentation
{
    public class BattleSceneController : MonoBehaviour
    {
        public static BattleSceneController Instance { get; private set; }

        public BattleSnapshot Snapshot { get; private set; }
        public BattleInputController InputState { get; private set; }
        public Camera MainCamera { get; private set; }
        public BattleResult Result { get; private set; }
        public bool ResultShown { get; private set; }
        public string SettleMessage { get; private set; }
        /// <summary>当前剧情节点。剧情可见时战场暂停，只有战斗节点才进入战斗。</summary>
        public StoryView Story { get; private set; }
        public bool StoryVisible { get; private set; } = true;
        public string StoryMessage { get; private set; }
        /// <summary>星图模式：停在 hub 节点时打开，战场相机与 HUD 全部让位。</summary>
        public StarMapSnapshot StarMap { get; private set; }
        public bool StarMapVisible { get; private set; }
        public string StarMapMessage { get; private set; }
        /// <summary>星图主界面的另外两页：装备升级与资源采集。</summary>
        public EquipmentUpgradeView Equipment { get; private set; }
        public string UpgradeMessage { get; private set; }
        public ResourceCollectionView Collection { get; private set; }
        public string CollectMessage { get; private set; }

        private CampaignFacade _facade;
        private Func<CampaignFacade> _facadeFactory;
        private bool _battleRunning;
        private BattleViewRegistry _registry;
        private BattleHud _hud;
        private TacticalMapView _map;
        public bool MapOpen { get; private set; }

        private const float DefaultCameraDistance = 14f;
        private const float MinCameraDistance = 6f;
        private const float MaxCameraDistance = 120f;
        private float _camDistance = DefaultCameraDistance;
        private int _battleCullingMask;
        private float _viewYaw;
        private float _viewPitch;
        private bool _waitingForFireRelease;
        private bool _scopeActive;
        public float ScopeMagnification { get; private set; } = 5f;
        public bool IsScoped => _scopeActive;
        private readonly List<ShipView> _hiddenShips = new List<ShipView>();

        public bool ControlsActive => !StoryVisible && !StarMapVisible &&
            Cursor.lockState == CursorLockMode.Locked &&
            !MapOpen && !ResultShown && !Input.GetKey(KeyCode.Escape) && !Input.GetKeyDown(KeyCode.M);
        public bool CanFire => ControlsActive && !_waitingForFireRelease;

        /// <summary>
        /// 由组合根调用：创建场景总控并把门面交进来。
        /// facadeFactory 用于结束后按 Enter 重开（重新装配一套 CampaignFacade）。
        /// </summary>
        public static BattleSceneController Launch(CampaignFacade facade, Func<CampaignFacade> facadeFactory)
        {
            if (facade == null) throw new ArgumentNullException("facade");
            GameObject go = new GameObject("BattleSceneController");
            BattleSceneController c = go.AddComponent<BattleSceneController>();
            c._facade = facade;
            c._facadeFactory = facadeFactory;
            return c;
        }

        private void Awake()
        {
            Instance = this;
            Time.fixedDeltaTime = 1f / 30f; // 与 BattleStartSpec.FixedStep 严格一致，Step 才是等间隔的

            StarfieldBuilder.Build();
            MainCamera = BuildCamera();
            _battleCullingMask = MainCamera.cullingMask;
            var mapObject = new GameObject("TacticalMap");
            mapObject.transform.SetParent(transform, false);
            _map = mapObject.AddComponent<TacticalMapView>();
            _map.Initialize();
            _map.Controller = this;

            GameObject views = new GameObject("BattleViews");
            _registry = views.AddComponent<BattleViewRegistry>();

            GameObject fxGo = new GameObject("BattleFx");
            BattleFx fx = fxGo.AddComponent<BattleFx>();
            _registry.Fx = fx;

            GameObject inputGo = new GameObject("BattleInput");
            InputState = inputGo.AddComponent<BattleInputController>();

            GameObject hudGo = new GameObject("BattleHud");
            _hud = hudGo.AddComponent<BattleHud>();
            _hud.Controller = this;
            _hud.Registry = _registry;
            _hud.Input = InputState;

            GameObject starMapGo = new GameObject("StarMapView");
            var starMapView = starMapGo.AddComponent<StarMapDemoView>();
            starMapView.Controller = this;

        }

        private void Start()
        {
            // Launch 在 AddComponent 返回后注入门面，Start 时依赖才已就绪。
            // 先展示新兵篇剧情；玩家推进到战斗节点才启动战场。
            StartCampaignFlow();
        }

        private static Camera BuildCamera()
        {
            GameObject go = new GameObject("BattleCamera");
            Camera cam = go.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.Skybox;
            cam.backgroundColor = new Color(0.01f, 0.01f, 0.03f);
            cam.fieldOfView = 60f;
            cam.cullingMask &= ~((1 << ShipView.ScopeHiddenLayer) | (1 << TacticalMapView.MapLayer));
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 20000f;
            go.tag = "MainCamera";
            go.transform.position = new Vector3(0f, 5f, -15f);
            go.transform.rotation = Quaternion.Euler(10f, 0f, 0f);
            return cam;
        }

        private void StartCampaignFlow()
        {
            _battleRunning = false;
            Result = null;
            ResultShown = false;
            SettleMessage = null;
            var start = _facade.StartCampaign();
            RefreshStory();
            StoryMessage = start.Success ? null : "剧情初始化失败：" + start.Error;
        }

        private void RefreshStory()
        {
            Story = _facade.ReadStory();
            ResultShown = false;

            // hub 节点整段交给星图：可接任务、任务详情与出发入口都在那里。
            StarMap = _facade.ReadStarMap();
            RefreshStrategicViews();
            if (StarMap != null && Story != null && Story.NodeId == StarMap.HubNodeId)
            {
                OpenStarMap();
                return;
            }

            CloseStarMap();
            StoryVisible = true;
            SetMapOpen(false, false);
            ReleasePointer();
        }

        /// <summary>
        /// 打开星图。相机保留但剔除全部层、改用纯色清屏，避免停止渲染时出现
        /// “No cameras rendering”；战斗视图整棵隐藏，HUD 由 StarMapVisible 抑制。
        /// </summary>
        private void OpenStarMap()
        {
            StoryVisible = false;
            StarMapVisible = true;
            ResultShown = false;
            StarMapMessage = null;
            SetMapOpen(false, false);
            if (MainCamera != null)
            {
                MainCamera.cullingMask = 0;
                MainCamera.clearFlags = CameraClearFlags.SolidColor;
                MainCamera.backgroundColor = new Color(0.01f, 0.013f, 0.03f);
            }
            if (_registry != null) _registry.gameObject.SetActive(false);
            ReleasePointer();
            StarMap = _facade.ReadStarMap();
        }

        private void CloseStarMap()
        {
            if (!StarMapVisible) return;
            StarMapVisible = false;
            StarMap = null;
            if (_registry != null) _registry.gameObject.SetActive(true);
            if (MainCamera != null)
            {
                MainCamera.cullingMask = _battleCullingMask;
                MainCamera.clearFlags = CameraClearFlags.Skybox;
            }
        }

        /// <summary>星图任务卡片上的「开始任务」。所有校验与推进仍由门面执行。</summary>
        public void StartStarMapMission(string missionKey)
        {
            if (_facade == null || !StarMapVisible) return;
            var result = _facade.StartStarMapMission(missionKey);
            if (!result.Success)
            {
                StarMapMessage = "无法开始任务：" + result.Error;
                StarMap = _facade.ReadStarMap();
                return;
            }
            StarMapMessage = null;
            RefreshStory();
        }

        private void RefreshStrategicViews()
        {
            if (_facade == null) return;
            Equipment = _facade.ReadEquipment();
            Collection = _facade.ReadCollection();
            UpgradeMessage = null;
            CollectMessage = null;
        }

        /// <summary>装备页点击升级。资源与等级都交给门面，表现层不自己扣钱。</summary>
        public void UpgradeEquipment(EntityId shipId, string dimensionId)
        {
            if (_facade == null || !StarMapVisible) return;
            var result = _facade.UpgradeEquipment(shipId, dimensionId);
            RefreshStrategicViews();
            UpgradeMessage = result.Success ? "升级完成" : "升级失败：" + result.Error;
        }

        /// <summary>进入矿洞：门面扣除本周期唯一一次采集会话。</summary>
        public CommandResult BeginMining()
        {
            if (_facade == null || !StarMapVisible)
                return CommandResult.Fail("NO_FACADE", "门面未装载或星图未打开");
            var result = _facade.BeginMining();
            Collection = _facade.ReadCollection();
            return result;
        }

        /// <summary>离开矿洞：关闭当前采集会话并刷新采集视图。</summary>
        public CommandResult EndMining()
        {
            if (_facade == null) return CommandResult.Ok();
            var result = _facade.EndMining();
            Collection = _facade.ReadCollection();
            return result;
        }

        /// <summary>矿洞内每挖到一块矿石，合金由门面按块入账。</summary>
        public CommandResult CollectAlloy()
        {
            if (_facade == null || !StarMapVisible)
                return CommandResult.Fail("NO_FACADE", "门面未装载或星图未打开");
            var result = _facade.CollectAlloy();
            RefreshStrategicViews();
            CollectMessage = result.Success ? "矿石折算合金已入账" : "采集失败：" + result.Error;
            return result;
        }

        public void ChooseStory(string choiceId)
        {
            if (_facade == null) return;
            var result = _facade.ChooseStoryOption(new StoryChoiceId(choiceId));
            RefreshStory();
            StoryMessage = result.Success ? null : "选择失败：" + result.Error;
        }

        public void BeginStoryBattle()
        {
            if (_facade == null || Story == null || Story.Battle == null) return;
            var prepared = _facade.PrepareStoryBattle();
            if (!prepared.Success)
            {
                StoryMessage = "无法进入战斗：" + prepared.Error;
                return;
            }
            StoryMessage = null;
            StartBattle();
        }

        public void RestartCampaign()
        {
            if (_facadeFactory != null) _facade = _facadeFactory();
            _battleRunning = false;
            StartCampaignFlow();
            StoryMessage = "新兵篇重新开始";
        }

        private void StartBattle()
        {
            if (StarMapVisible) CloseStarMap();
            StoryVisible = false;
            StoryMessage = null;
            _battleRunning = true;
            SetMapOpen(false, false);
            Result = null;
            ResultShown = false;
            SettleMessage = null;
            RestoreScopeShip();
            _scopeActive = false;
            _registry.ResetAll();
            _registry.Fx.ClearAll();

            // 与 CLI 同一套敌舰编成：3 艘巡逻艇，Z=520（战场中心 Z=260 前方 260 km）。
            // 统一走完整启动请求；任务配置解析接入后由请求携带模式/航线/难度/敌舰装备。
            var request = new BattleLaunchRequest
            {
                EnemyShipIds = new[]
                {
                    new EntityId("enemy.0"),
                    new EntityId("enemy.1"),
                    new EntityId("enemy.2")
                },
                Mode = BattleMode.DestroyAll,
                TimeLimitSeconds = 300f
            };
            _facade.LaunchBattle(request);
            Snapshot = _facade.ReadBattleSnapshot();
            InputState.ResetFor(null);
            _hud.ResetAssistFeedback();
            _map.ResetFor(Snapshot);
            ResetViewToShip();
            MainCamera.fieldOfView = 60f;
            ScopeMagnification = 5f;
            CapturePointer();
        }

        private void FixedUpdate()
        {
            if (_facade == null || !_battleRunning) return;

            if (Snapshot == null) Snapshot = _facade.ReadBattleSnapshot();

            InputState.Tick(_facade, Snapshot);
            _facade.StepBattle();

            Snapshot = _facade.ReadBattleSnapshot();
            _registry.HandleEvents(_facade.DrainBattleEvents());
            _registry.HandleEscortReassignments(_facade.DrainEscortReassignments());
        }

        private void Update()
        {
            // 星图是纯 GUI 界面：战场不推进、相机不追舰，也不接受战斗输入。
            if (StarMapVisible) return;
            if (StoryVisible)
            {
                if (Story != null && Story.IsEnding && Input.GetKeyDown(KeyCode.Return)) RestartCampaign();
                return;
            }
            if (!_battleRunning) return;

            if (Snapshot != null) _registry.Sync(Snapshot);

            if (!ResultShown && Input.GetKeyDown(KeyCode.M)) SetMapOpen(!MapOpen, true);
            else if (MapOpen && Input.GetKeyDown(KeyCode.Escape)) SetMapOpen(false, false);
            if (MapOpen)
            {
                _map.Refresh(Snapshot);
                _map.HandleInput();
            }
            else UpdateOrbit();

            if (!ResultShown && _facade.TryGetBattleResult(out BattleResult result))
            {
                Result = result;
                ResultShown = true;
                SetMapOpen(false, false);
                ReleasePointer();
                CommandResult settle = _facade.SettleBattle(result.BattleId);
                SettleMessage = settle.Success
                    ? "结算完成：击沉 " + result.DestroyedEnemyIds.Length + " / 损失 " + result.LostAllyIds.Length +
                      "，用时 " + result.ElapsedSeconds.ToString("0") + " s"
                    : "结算失败：" + settle.Error;
                Debug.Log("[BattleDemo] " + SettleMessage);
                _battleRunning = false;
                RefreshStory();
            }
        }

        public CommandResult NavigateSelectedSquad(Vec3 target)
        {
            return _facade.SubmitCombatCommand(new SquadNavigationCommand
            {
                SquadIndex = InputState.CurrentSquadIndex,
                TargetX = target.X, TargetY = target.Y, TargetZ = target.Z
            });
        }

        private void SetMapOpen(bool open, bool captureOnClose)
        {
            MapOpen = open;
            _map.CancelSelection();
            _map.gameObject.SetActive(open);
            MainCamera.enabled = !open;
            if (open)
            {
                _scopeActive = false;
                ReleasePointer();
                _map.Refresh(Snapshot);
            }
            else if (captureOnClose && !ResultShown) CapturePointer();
        }

        public static float ScopeFieldOfView(float magnification)
        {
            // 使用投影比例计算光学倍率，60° 普通视野对应 5x≈13.17°、20x≈3.31°。
            return (float)(2.0 * Math.Atan(Math.Tan(Math.PI / 6.0) /
                Mathf.Clamp(magnification, 5f, 20f)) * 180.0 / Math.PI);
        }

        private void LateUpdate()
        {
            if (StarMapVisible) return;
            // 所有舰体 View 更新后再追踪，使用同一份显示位置避免相对抖动。
            FollowCamera();
            float targetFov = _scopeActive ? ScopeFieldOfView(ScopeMagnification) : 60f;
            MainCamera.fieldOfView = Mathf.Lerp(MainCamera.fieldOfView, targetFov,
                1f - (float)Math.Exp(-12f * Time.deltaTime));
        }

        private void OnDestroy()
        {
            if (Instance == this)
            {
                ReleasePointer();
                Instance = null;
            }
        }

        private void CapturePointer()
        {
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
            // 用于重新捕获光标的点击不应同时发射。
            _waitingForFireRelease = true;
        }

        private void ReleasePointer()
        {
            RestoreScopeShip();
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        private void OnApplicationFocus(bool focused)
        {
            if (!focused) ReleasePointer();
        }

        private void OnDisable()
        {
            if (Instance == this)
            {
                SetMapOpen(false, false);
                ReleasePointer();
            }
        }

        private void ResetViewToShip()
        {
            ShipSnapshot player = FindPlayerShip();
            _viewYaw = player != null ? player.Yaw : 0f;
            _viewPitch = player != null ? Mathf.Clamp(player.Pitch, -80f, 80f) : 0f;
            _camDistance = DefaultCameraDistance;
        }

        /// <summary>世界空间观察方向独立于舰体姿态，右键只控制瞄准镜。</summary>
        private void UpdateOrbit()
        {
            if (Input.GetKeyDown(KeyCode.Escape)) ReleasePointer();
            else if (!ResultShown && Cursor.lockState != CursorLockMode.Locked &&
                     Input.GetMouseButtonDown(0))
            {
                CapturePointer();
                return;
            }

            if (!Input.GetMouseButton(0)) _waitingForFireRelease = false;
            if (ControlsActive)
            {
                if (Input.GetKeyDown(KeyCode.R)) ResetViewToShip();
                bool scoped = Input.GetMouseButton(1);
                if (scoped)
                    ScopeMagnification = Mathf.Clamp(ScopeMagnification *
                        (float)Math.Exp(Input.mouseScrollDelta.y * 0.18f), 5f, 20f);
                else
                    _camDistance = Mathf.Clamp(_camDistance - Input.mouseScrollDelta.y * 2.4f,
                        MinCameraDistance, MaxCameraDistance);
                float sensitivity = scoped ? 2.5f / ScopeMagnification : 2.5f;
                _viewYaw = (_viewYaw + Input.GetAxis("Mouse X") * sensitivity) % 360f;
                _viewPitch = Mathf.Clamp(_viewPitch - Input.GetAxis("Mouse Y") * sensitivity, -80f, 80f);
            }


        }

        /// <summary>位置跟随显示中的旗舰，旋转只使用鼠标观察方向。</summary>
        private void FollowCamera()
        {
            ShipSnapshot player = FindPlayerShip();
            if (player == null)
            {
                _scopeActive = false;
                RestoreScopeShip();
                return;
            }

            ShipView view = _registry.TryGetShipView(player.ShipId);
            Vector3 pos = view != null
                ? view.transform.position : SimMath.ToWorld(player.X, player.Y, player.Z);
            Vector3 pivot = pos + Vector3.up * 1.8f;
            Vector3 scopePosition = view != null ? view.ScopePosition : pivot;
            bool scopeRequested = ControlsActive && Input.GetMouseButton(1);
            if (scopeRequested != _scopeActive)
            {
                // 切换前先记录中心射线的世界落点，再从新观察位置看向它。
                if (BattleInputController.TryReticleAimPoint(MainCamera, Snapshot, out Vector3 aimPoint))
                {
                    Vector3 origin = scopeRequested ? scopePosition : pivot;
                    Vector3 direction = aimPoint - origin;
                    if (direction.sqrMagnitude > 1e-6f)
                    {
                        _viewYaw = (float)Math.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
                        _viewPitch = Mathf.Clamp(-(float)Math.Atan2(direction.y,
                            Math.Sqrt(direction.x * direction.x + direction.z * direction.z)) *
                            Mathf.Rad2Deg, -80f, 80f);
                    }
                }
                _scopeActive = scopeRequested;
            }

            if (!_scopeActive) RestoreScopeShip();
            else if (Snapshot.Ships != null)
            {
                // 瞄准镜剔除友军模型，包含当前主舰和周围护航舰；战斗仿真继续运行。
                foreach (var ship in Snapshot.Ships)
                {
                    if (!ship.IsAlly) continue;
                    ShipView friendly = _registry.TryGetShipView(ship.ShipId);
                    if (friendly == null || _hiddenShips.Contains(friendly)) continue;
                    friendly.SetScopeHidden(true);
                    _hiddenShips.Add(friendly);
                }
            }

            Quaternion rotation = Quaternion.Euler(_viewPitch, _viewYaw, 0f);
            MainCamera.transform.position = _scopeActive
                ? scopePosition : pivot - rotation * Vector3.forward * _camDistance;
            MainCamera.transform.rotation = rotation;
        }

        private void RestoreScopeShip()
        {
            foreach (ShipView ship in _hiddenShips)
                if (ship != null) ship.SetScopeHidden(false);
            _hiddenShips.Clear();
        }

        private ShipSnapshot FindPlayerShip()
        {
            if (Snapshot == null || Snapshot.Ships == null) return null;
            int squad = InputState != null ? InputState.CurrentSquadIndex : 0;
            for (int i = 0; i < Snapshot.Ships.Length; i++)
            {
                ShipSnapshot s = Snapshot.Ships[i];
                if (s.IsAlly && s.SquadIndex == squad &&
                    s.Role == StarPawn.Combat.Contracts.SquadRole.Flagship && s.IsAlive) return s;
            }
            return null;
        }
    }
}
