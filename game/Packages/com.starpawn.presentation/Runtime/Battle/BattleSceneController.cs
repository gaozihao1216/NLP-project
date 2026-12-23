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
        public BattleStartSpec BattleSpec { get; private set; }
        public BattleIconCatalog Icons { get; } = new BattleIconCatalog();
        public IBattleIconVisibilityPolicy IconVisibility { get; } = new DefaultBattleIconVisibilityPolicy();
        public IWorldIconStyleResolver WorldIconStyles { get; private set; }
        public IMapIconStyleResolver MapIconStyles { get; private set; }
        public BattleInputController InputState { get; private set; }
        public Camera MainCamera { get; private set; }
        public BattleResult Result { get; private set; }
        public bool ResultShown { get; private set; }
        public string SettleMessage { get; private set; }
        /// <summary>剧情节点。默认关闭，旧剧情入口通过 StartCampaignFlow 打开。</summary>
        public StoryView Story { get; private set; }
        public bool StoryVisible { get; private set; }
        public string StoryMessage { get; private set; }
        /// <summary>战略星图：与战术地图独立，打开时暂停战斗并隐藏战斗视图。</summary>
        public StarMapSnapshot StarMap { get; private set; }
        public bool StarMapVisible { get; private set; }
        public string StarMapMessage { get; private set; }
        public StarPawn.Fleet.Contracts.EquipmentUpgradeView Equipment { get; private set; }
        public string UpgradeMessage { get; private set; }
        public ResourceCollectionView Collection { get; private set; }
        public string CollectMessage { get; private set; }
        public StarPawn.Fleet.Contracts.FleetRepairView Repair { get; private set; }
        public string RepairMessage { get; private set; }

        private CampaignFacade _facade;
        private Func<CampaignFacade> _facadeFactory;
        private bool _battleRunning;
        private bool _storyFlow;
        public bool CanReturnToStory => _storyFlow;
        private BattleViewRegistry _registry;
        private BattleHud _hud;
        private TacticalMapView _map;
        public bool MapOpen { get; private set; }

        /// <summary>技能选点期间等待部署的单位类型；None 表示普通地图导航。</summary>
        public UnitKind PendingSkillUnitKind { get; private set; }
        public bool SkillSelectionActive => PendingSkillUnitKind != UnitKind.Core;
        /// <summary>当前技能键对应僚机小队。后续加巡逻舰技能时在这里扩展定义 ID。</summary>
        public const string WingmanSkillDefinitionId = BattleHudData.Wingman;
        private string _pendingWingmanSkillId = WingmanSkillDefinitionId;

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
        public static BattleSceneController Launch(CampaignFacade facade, Func<CampaignFacade> facadeFactory,
            BattleIconAsset[] iconAssets = null)
        {
            if (facade == null) throw new ArgumentNullException("facade");
            GameObject go = new GameObject("BattleSceneController");
            BattleSceneController c = go.AddComponent<BattleSceneController>();
            c._facade = facade;
            c._facadeFactory = facadeFactory;
            c.Icons.Register(iconAssets);
            return c;
        }

        private void Awake()
        {
            Instance = this;
            WorldIconStyles = new DefaultWorldIconStyleResolver(CheckLock, IconVisibility);
            MapIconStyles = new DefaultMapIconStyleResolver(IconVisibility);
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
            _hud.Input = InputState;

            GameObject starMapGo = new GameObject("StarMapView");
            var starMapView = starMapGo.AddComponent<StarMapDemoView>();
            starMapView.Controller = this;
        }

        private void Start()
        {
            // Launch 在 AddComponent 返回后注入门面，Start 时依赖才已就绪。
            // 默认进入合并后的剧情/星图流程；需要从战斗沙盒直接开战时调用 StartBattle 即可。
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

        /// <summary>
        /// 旧剧情/星图入口。默认演示直接从关卡进战斗；这里保留完整战略流程，
        /// 需要在剧情节点开始时由外部调用（例如自定义启动器）。
        /// </summary>
        public void StartCampaignFlow()
        {
            _battleRunning = false;
            _storyFlow = true;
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
            if (_hud != null) _hud.gameObject.SetActive(false);
            ReleasePointer();
            StarMap = _facade.ReadStarMap();
        }

        private void CloseStarMap()
        {
            if (!StarMapVisible) return;
            StarMapVisible = false;
            StarMap = null;
            if (_registry != null) _registry.gameObject.SetActive(true);
            if (_hud != null) _hud.gameObject.SetActive(true);
            if (MainCamera != null)
            {
                MainCamera.cullingMask = _battleCullingMask;
                MainCamera.clearFlags = CameraClearFlags.Skybox;
            }
        }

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
            Repair = _facade.ReadRepairView();
            UpgradeMessage = null;
            CollectMessage = null;
            RepairMessage = null;
        }

        public void UpgradeEquipment(EntityId shipId, string dimensionId)
        {
            if (_facade == null || !StarMapVisible) return;
            var result = _facade.UpgradeEquipment(shipId, dimensionId);
            RefreshStrategicViews();
            UpgradeMessage = result.Success ? "升级完成" : "升级失败：" + result.Error;
        }

        /// <summary>星图战舰维修页：扣合金并修满一艘受损舰，随后刷新余额与舰队视图。</summary>
        public void RepairShip(EntityId shipId)
        {
            if (_facade == null || !StarMapVisible) return;
            var result = _facade.RepairShip(shipId);
            RefreshStrategicViews();
            RepairMessage = result.Success ? "维修完成" : "维修失败：" + result.Error;
        }

        public CommandResult BeginMining()
        {
            if (_facade == null || !StarMapVisible)
                return CommandResult.Fail("NO_FACADE", "门面未装载或星图未打开");
            var result = _facade.BeginMining();
            Collection = _facade.ReadCollection();
            return result;
        }

        public CommandResult EndMining()
        {
            if (_facade == null) return CommandResult.Ok();
            var result = _facade.EndMining();
            Collection = _facade.ReadCollection();
            return result;
        }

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
            StartBattle(true);
        }

        public void RestartCampaign()
        {
            if (_facadeFactory != null) _facade = _facadeFactory();
            _battleRunning = false;
            StartCampaignFlow();
            StoryMessage = "新兵篇重新开始";
        }

        private void StartBattle() => StartBattle(false);

        private void StartBattle(bool useStoryLaunch)
        {
            _storyFlow = useStoryLaunch;
            if (StarMapVisible) CloseStarMap();
            StoryVisible = false;
            StoryMessage = null;
            _battleRunning = true;
            PendingSkillUnitKind = UnitKind.Core;
            _pendingWingmanSkillId = WingmanSkillDefinitionId;
            SetMapOpen(false, false);
            Result = null;
            ResultShown = false;
            SettleMessage = null;
            RestoreScopeShip();
            _scopeActive = false;
            _registry.ResetAll();
            _registry.Fx.ClearAll();

            if (useStoryLaunch)
            {
                BattleSpec = _facade.LaunchBattle(new BattleLaunchRequest
                {
                    EnemyShipIds = new[]
                    {
                        new EntityId("enemy.0"), new EntityId("enemy.1"), new EntityId("enemy.2")
                    },
                    Mode = BattleMode.DestroyAll,
                    TimeLimitSeconds = 300f
                });
            }
            else BattleSpec = _facade.LaunchDemoBattle();
            Snapshot = _facade.ReadBattleSnapshot();
            InputState.ResetFor(null);
            InputState.BindSnapshot(_facade, Snapshot);
            _hud.ResetAssistFeedback();
            _map.ResetFor(Snapshot);
            ResetViewToShip();
            MainCamera.fieldOfView = 60f;
            ScopeMagnification = 5f;
            CapturePointer();
        }

        private void FixedUpdate()
        {
            if (_facade == null || StoryVisible || StarMapVisible || !_battleRunning) return;

            if (Snapshot == null) Snapshot = _facade.ReadBattleSnapshot();

            InputState.Tick(_facade, Snapshot);
            _facade.StepBattle();

            Snapshot = _facade.ReadBattleSnapshot();
            InputState.BindSnapshot(_facade, Snapshot);
            _registry.HandleEvents(_facade.DrainBattleEvents(), Snapshot);
            _registry.HandleEscortReassignments(_facade.DrainEscortReassignments());
        }

        private void Update()
        {
            if (StoryVisible || StarMapVisible) return;
            if (Snapshot != null) _registry.Sync(Snapshot);

            if (!ResultShown && Input.GetKeyDown(KeyCode.M))
            {
                CancelSkillSelection();
                SetMapOpen(!MapOpen, true);
            }
            else if (MapOpen && Input.GetKeyDown(KeyCode.Escape))
            {
                CancelSkillSelection();
                SetMapOpen(false, false);
            }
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
            }

            if (ResultShown && Input.GetKeyDown(KeyCode.Return))
            {
                if (_storyFlow) ReturnToStory();
                else
                {
                    if (_facadeFactory != null) _facade = _facadeFactory();
                    StartBattle();
                }
            }
        }

        /// <summary>结算后回到当前剧情节点/星图，保留本次结算状态，不重新开战。</summary>
        public void ReturnToStory()
        {
            if (_facade == null) return;
            _battleRunning = false;
            Result = null;
            ResultShown = false;
            RefreshStory();
        }

        public CommandResult NavigateSelectedSquad(Vec3 target)
        {
            return _facade.SubmitCombatCommand(new SquadNavigationCommand
            {
                SquadIndex = InputState.CurrentSquadIndex,
                TargetX = target.X, TargetY = target.Y, TargetZ = target.Z
            });
        }

        /// <summary>
        /// V 键统一入口（长按）：按当前选中的僚机类型走同一套判断——没有僚机时进入部署选点；
        /// 已有僚机时接管 / 释放领头机视角。
        /// </summary>
        public void HandleSkillKey()
        {
            if (ResultShown || _facade == null || InputState == null) return;
            string wingmanSkillId = SelectedWingmanSkillId();
            var skill = BattleHudData.ResolveWingman(Snapshot, InputState.PlayerShipId, SkillSelectionActive,
                wingmanSkillId);
            switch (skill.Action)
            {
                case WingmanAction.Release: ReleaseWingmanControl(); break;
                case WingmanAction.TakeControl: TakeWingmanControl(skill.LeaderId); break;
                case WingmanAction.Deploy: BeginWingmanSkillSelection(); break;
                case WingmanAction.Unavailable: InputState.SetCommandError(BattleHudData.DisabledText(skill.Status.DisabledReason)); break;
            }
        }

        public CommandResult CheckLock(EntityId source, EntityId target) => _facade.CheckBattleLock(source, target);

        private void TakeWingmanControl(EntityId leader)
        {
            var result = _facade.SubmitCombatCommand(new ControlSkillUnitCommand
            {
                ShipId = leader,
                TakeControl = true
            });
            if (!result.Success)
            {
                InputState.SetCommandError(result.Error.ToString());
                return;
            }
            InputState.SetControlledWingman(leader);
            Snapshot = _facade.ReadBattleSnapshot();
            InputState.BindSnapshot(_facade, Snapshot);
            ResetViewToShip();
        }

        private void ReleaseWingmanControl()
        {
            var result = _facade.SubmitCombatCommand(new ControlSkillUnitCommand
            {
                ShipId = InputState.ControlledWingmanId,
                TakeControl = false
            });
            if (!result.Success)
            {
                InputState.SetCommandError(result.Error.ToString());
                return;
            }
            InputState.SetControlledWingman(default(EntityId));
            Snapshot = _facade.ReadBattleSnapshot();
            InputState.BindSnapshot(_facade, Snapshot);
            ResetViewToShip();
        }

        /// <summary>
        /// 技能键入口：自动打开战术地图，并把地图切到"选择僚机自主巡航航点"模式。
        /// 释放成功后，僚机按这个航点部署；接敌时自主交战，失去目标后返回该航点。
        /// </summary>
        /// <summary>当前操纵对象可用的僚机类型中，输入层选中的那一项（只有一个类型时回落到默认）。</summary>
        private string SelectedWingmanSkillId()
        {
            if (InputState == null) return WingmanSkillDefinitionId;
            string[] forms = BattleHudData.WingmanForms(Snapshot, InputState.PlayerShipId);
            if (forms.Length == 0) return WingmanSkillDefinitionId;
            return forms[Mathf.Clamp(InputState.WingmanFormIndex, 0, forms.Length - 1)];
        }

        public void BeginWingmanSkillSelection()
        {
            if (ResultShown || _facade == null || InputState == null) return;
            if (InputState.PlayerShipId.IsEmpty)
            {
                InputState.SetCommandError("没有可选技能释放舰");
                return;
            }
            _pendingWingmanSkillId = SelectedWingmanSkillId();
            PendingSkillUnitKind = UnitKind.Wingman;
            if (!MapOpen) SetMapOpen(true, false);
            _map.BeginSkillSelection(UnitKind.Wingman);
        }

        /// <summary>地图确认按钮：提交 DeploySkillUnitCommand，成功后退出技能选点并关闭地图。</summary>
        public CommandResult DeploySkillUnit(Vec3 target)
        {
            if (!SkillSelectionActive || _facade == null || InputState == null)
                return CommandResult.Fail("NO_SKILL_SELECTION", "当前没有待部署技能");

            var result = _facade.SubmitCombatCommand(new DeploySkillUnitCommand
            {
                ShipId = InputState.PlayerShipId,
                DefinitionId = _pendingWingmanSkillId,
                TargetX = target.X, TargetY = target.Y, TargetZ = target.Z
            });
            if (result.Success)
            {
                CancelSkillSelection();
                SetMapOpen(false, true);
            }
            return result;
        }

        public void CancelSkillSelection()
        {
            PendingSkillUnitKind = UnitKind.Core;
            if (_map != null) _map.CancelSelection();
        }

        private void SetMapOpen(bool open, bool captureOnClose)
        {
            MapOpen = open;
            _map.CancelSelection();
            _map.gameObject.SetActive(open);
            if (MainCamera != null) MainCamera.enabled = !open;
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
            // 所有舰体 View 更新后再追踪，使用同一份显示位置避免相对抖动。
            FollowCamera();
            float targetFov = _scopeActive ? ScopeFieldOfView(ScopeMagnification) : 60f;
            MainCamera.fieldOfView = Mathf.Lerp(MainCamera.fieldOfView, targetFov,
                1f - (float)Math.Exp(-12f * Time.deltaTime));
        }

        private void OnDestroy()
        {
            Icons.Dispose();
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
                if (_map != null) SetMapOpen(false, false);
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

        /// <summary>给表现层图标解析统一提供显示上下文，避免各处自行读 MapOpen / 望远镜状态。</summary>
        public BattleIconDisplayContext BuildIconContext(EntityId inspectedId = default(EntityId))
        {
            EntityId playerId = InputState != null ? InputState.PlayerShipId : default(EntityId);
            EntityId lockedId = default(EntityId);
            EntityId selectedId = default(EntityId);
            ShipSnapshot player = FindPlayerShip();
            if (player != null) lockedId = player.LockedTargetId;
            if (Snapshot != null && Snapshot.Ships != null)
            {
                int squad = InputState != null ? InputState.CurrentSquadIndex : 0;
                foreach (ShipSnapshot ship in Snapshot.Ships)
                {
                    if (!ship.IsAlive || !ship.IsAlly || ship.SquadIndex != squad ||
                        ship.Role != SquadRole.Flagship) continue;
                    selectedId = ship.ShipId;
                    break;
                }
            }
            return new BattleIconDisplayContext(IsScoped, MapOpen, playerId,
                lockedId, selectedId, inspectedId);
        }

        private ShipSnapshot FindPlayerShip()
        {
            if (Snapshot == null || Snapshot.Ships == null) return null;
            // 输入目标优先：接管僚机时相机跟随领头机；否则回落到当前分队主舰。
            EntityId target = InputState != null ? InputState.PlayerShipId : default(EntityId);
            if (!target.IsEmpty)
            {
                for (int i = 0; i < Snapshot.Ships.Length; i++)
                    if (Snapshot.Ships[i].ShipId == target && Snapshot.Ships[i].IsAlive)
                        return Snapshot.Ships[i];
            }

            int squad = InputState != null ? InputState.CurrentSquadIndex : 0;
            for (int i = 0; i < Snapshot.Ships.Length; i++)
            {
                ShipSnapshot s = Snapshot.Ships[i];
                if (s.IsAlly && s.SquadIndex == squad &&
                    s.Role == SquadRole.Flagship && s.IsAlive) return s;
            }
            return null;
        }
    }
}
