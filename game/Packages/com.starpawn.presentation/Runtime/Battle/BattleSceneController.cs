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
using StarPawn.Foundation;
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

        private CampaignFacade _facade;
        private Func<CampaignFacade> _facadeFactory;
        private BattleViewRegistry _registry;
        private BattleHud _hud;
        private TacticalMapView _map;
        public bool MapOpen { get; private set; }

        /// <summary>技能选点期间等待部署的单位类型；None 表示普通地图导航。</summary>
        public UnitKind PendingSkillUnitKind { get; private set; }
        public bool SkillSelectionActive => PendingSkillUnitKind != UnitKind.Core;
        /// <summary>当前技能键对应僚机小队。后续加巡逻舰技能时在这里扩展定义 ID。</summary>
        public const string WingmanSkillDefinitionId = "skill.wingman";

        private const float DefaultCameraDistance = 14f;
        private const float MinCameraDistance = 6f;
        private const float MaxCameraDistance = 120f;
        private float _camDistance = DefaultCameraDistance;
        private float _viewYaw;
        private float _viewPitch;
        private bool _waitingForFireRelease;
        private bool _scopeActive;
        public float ScopeMagnification { get; private set; } = 5f;
        public bool IsScoped => _scopeActive;
        private readonly List<ShipView> _hiddenShips = new List<ShipView>();

        public bool ControlsActive => Cursor.lockState == CursorLockMode.Locked &&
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

        }

        private void Start()
        {
            // Launch 在 AddComponent 返回后注入门面，Start 时依赖才已就绪。
            StartBattle();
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

        private void StartBattle()
        {
            PendingSkillUnitKind = UnitKind.Core;
            SetMapOpen(false, false);
            Result = null;
            ResultShown = false;
            SettleMessage = null;
            RestoreScopeShip();
            _scopeActive = false;
            _registry.ResetAll();
            _registry.Fx.ClearAll();

            // 与 CLI 同一套敌舰编成：3 艘巡逻艇，2600 km 正面。
            EntityId[] enemies =
            {
                new EntityId("enemy.0"),
                new EntityId("enemy.1"),
                new EntityId("enemy.2")
            };
            _facade.LaunchBattle(enemies);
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
            if (_facade == null) return;

            if (Snapshot == null) Snapshot = _facade.ReadBattleSnapshot();

            InputState.Tick(_facade, Snapshot);
            _facade.StepBattle();

            Snapshot = _facade.ReadBattleSnapshot();
            _registry.HandleEvents(_facade.DrainBattleEvents());
            _registry.HandleEscortReassignments(_facade.DrainEscortReassignments());
        }

        private void Update()
        {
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
                if (_facadeFactory != null) _facade = _facadeFactory();
                StartBattle();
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

        /// <summary>
        /// V 键统一入口：没有僚机时进入部署选点；已有僚机时接管 / 释放领头机视角。
        /// </summary>
        public void HandleSkillKey()
        {
            if (ResultShown || _facade == null || InputState == null) return;
            if (!InputState.ControlledWingmanId.IsEmpty)
            {
                ReleaseWingmanControl();
                return;
            }

            ShipSnapshot leader = FindActiveWingmanLeader();
            if (leader != null) TakeWingmanControl(leader);
            else BeginWingmanSkillSelection();
        }

        private void TakeWingmanControl(ShipSnapshot leader)
        {
            var result = _facade.SubmitCombatCommand(new ControlSkillUnitCommand
            {
                ShipId = leader.ShipId,
                TakeControl = true
            });
            if (!result.Success)
            {
                InputState.SetCommandError(result.Error.ToString());
                return;
            }
            InputState.SetControlledWingman(leader.ShipId);
            ResetViewToShip();
        }

        private void ReleaseWingmanControl()
        {
            var result = _facade.SubmitCombatCommand(new ControlSkillUnitCommand
            {
                ShipId = InputState.ControlledWingmanId,
                TakeControl = false
            });
            if (!result.Success) InputState.SetCommandError(result.Error.ToString());
            InputState.SetControlledWingman(default(EntityId));
            ResetViewToShip();
        }

        private ShipSnapshot FindActiveWingmanLeader()
        {
            if (Snapshot == null || Snapshot.SkillUnits == null || Snapshot.Ships == null) return null;
            for (int i = 0; i < Snapshot.SkillUnits.Length; i++)
            {
                var unit = Snapshot.SkillUnits[i];
                if (unit.Kind != UnitKind.Wingman || unit.LeaderId.IsEmpty) continue;
                for (int j = 0; j < Snapshot.Ships.Length; j++)
                    if (Snapshot.Ships[j].ShipId == unit.LeaderId && Snapshot.Ships[j].IsAlive)
                        return Snapshot.Ships[j];
            }
            return null;
        }

        /// <summary>
        /// 技能键入口：自动打开战术地图，并把地图切到"选择僚机自主巡航航点"模式。
        /// 释放成功后，僚机按这个航点部署；接敌时自主交战，失去目标后返回该航点。
        /// </summary>
        public void BeginWingmanSkillSelection()
        {
            if (ResultShown || _facade == null || InputState == null) return;
            if (InputState.PlayerShipId.IsEmpty)
            {
                InputState.SetCommandError("没有可选技能释放舰");
                return;
            }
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
                DefinitionId = WingmanSkillDefinitionId,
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
