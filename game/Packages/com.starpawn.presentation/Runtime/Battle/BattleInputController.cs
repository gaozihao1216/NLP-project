// 玩家输入 → 战斗命令。键位以 docs/战斗层.md 第 3 节为准（2026-11-30 分队版）。
//
// 分档（combat-controls.md §0）：
//   核心  W/S 俯仰、A/D 偏航、空格 推力档循环
//   常用  左键 / Z 长按开火、Tab 锁定、1/2/3/4 切换分队
//   辅助  Q/E 滚转、F 飞控、F1/F2/F3/F4 能源档（导航/均衡/交战/防御）、G 速度对齐、X 自动制动
//   高级  Shift 反推
//
// 多形态技能槽（短按切换形态 / 长按 0.8 s 释放当前形态）：
//   H 短按切电子战形态（干扰 ↔ 主动探测），H 长按释放当前显示的形态；
//   Z 短按切武器炮种（主炮/副炮/光束），Z 长按按住开火；
//   V 短按切僚机类型，V 长按执行当前类型的部署/接管/释放。
//   原 B/N/T 直按键保留，N/T 按下时也把电子槽形态拨到对应项。
//
// 分队切换：1/2/3/4 把操舵/开火/锁定的接收舰切到该分队的主舰，相机与地图选中态同步。
// 切换时清空本地的锁定与炮种选择；推力档位按分队分别保留，切回原主舰时恢复它的推进档位。
//
// 手动接管（ combat-controls.md §2）：按住姿态键/Shift 或按空格换档，除了取消辅助，
// 也会取消**当前分队主舰的导航任务**（SquadCancelNavigationCommand，先于本步操舵命令提交）；
// 副舰的编队保持不受影响。
//
// 辅助模式（combat-controls.md §2.3）：G / X 一键开、再按取消；两种之间直接互切。
// **持续发送 ≠ 主动接管**：Tick 每 tick 都发 HelmCommand，但那只代表「当前控制状态」，
// 不能拿它去取消辅助——否则辅助每 tick 都会被打断。真正的接管信号只有两个：
//   1) 玩家按住姿态键（WASD/QE）或 Shift 反推（Tick 里判，先发 Off 再发 HelmCommand）；
//   2) 玩家按了空格（Update 里判，档位循环本身就是一次推力指令）。
// 顺序不能反：命令按提交顺序生效，先 Helm 后 Off 会把刚写进去的手动推力清零。
//
// 鼠标三维瞄准（§2.1，锁定微调除外）：
//   中心准星压在舰上 → 射线与包围球求交，取最近命中点；
//   中心准星在空白处 → 射线与"距相机 200 km、垂直于相机朝向的过场平面"求交；
//   已锁定       → 不发 AimCommand（仿真按锁定目标解提前量；±3° 微调待契约支持，
//                  见 combat-controls.md 缺口清单"鼠标只能给世界点"一行）。
//
// sticky 与按住有效的区别（§2）：
//   角加速度输入按住有效（仿真每 tick 清零）；推力档位与飞控 sticky；开火按住连射。
//
// 能量四档（导航/均衡/交战/防御）的具体比例与 Domain 的 PowerAllocation.ForPreset 一致；
// 但 Presentation 不引用 Domain（asmdef 边界），所以这里显式写值——
// 改档位比例时两处要同步，这一条写在两边的注释里互相提醒。

using UnityEngine;
using StarPawn.Application;
using StarPawn.Combat.Contracts;
using StarPawn.Foundation;
using EntityId = StarPawn.Foundation.EntityId;

namespace StarPawn.Presentation
{
    public class BattleInputController : MonoBehaviour
    {
        /// <summary>推力档位循环（combat-controls.md §2：0 → 1/3 → 2/3 → 1 → 0；档位数[待定]，按文档示例四档）。</summary>
        private static readonly float[] ThrustSteps = { 0f, 1f / 3f, 2f / 3f, 1f };
        /// <summary>中心准星拾取舰用的包围球半径（km）。舰体碰撞半径 0.2–0.37，拾取放宽到 1 km 好点。</summary>
        private const float PickRadiusKm = 3f;
        /// <summary>空白处瞄准的过场平面距离（km，距相机，§2.1）。</summary>
        private const float AimPlaneDistanceKm = 2000f;

        /// <summary>玩家操控的旗舰。快照里找不到（阵亡）时 HasPlayer=false，不发操舵命令。</summary>
        public EntityId PlayerShipId { get; private set; }
        public bool HasPlayer { get; private set; }
        /// <summary>玩家当前接管的僚机领头机；空表示正在操控常规分队主舰。</summary>
        public EntityId ControlledWingmanId { get; private set; }
        /// <summary>当前操作分队（1/2/3/4 切换，0 起算）。操舵/开火/锁定的接收舰 = 该分队主舰。</summary>
        public int CurrentSquadIndex { get; private set; }

        public float ThrustSetpoint { get; private set; }
        public bool FlightAssist { get; private set; }
        public EntityId LockedTargetId { get; private set; }
        public PowerPreset PowerMode { get; private set; }
        /// <summary>未锁定且本 tick 鼠标给出了瞄准点时为 true（HUD 显示瞄准模式用）。</summary>
        public bool ManualAimActive { get; private set; }

        /// <summary>
        /// 最近一次请求的辅助模式（含 Off）。HUD 用它说清「刚结束的是哪一种辅助」：
        /// 静止的舰开对齐会在同一 tick 里开完又结束，快照里从头到尾都是 Off，
        /// 只有发起方知道刚才点的是 G 还是 X。
        /// </summary>
        public AssistMode AssistRequested { get; private set; }

        /// <summary>最近一次被拒绝的命令 / 输入提示（HUD 显示失败原因，不再靠猜）。</summary>
        private string _lastCommandError;
        private float _lastCommandErrorAt = -999f;
        /// <summary>最近一次命令拒绝，2.5 秒后自动过期——避免成功后长期挂着过期错误。</summary>
        public string LastCommandError
        {
            get => Time.realtimeSinceStartup - _lastCommandErrorAt <= 2.5f ? _lastCommandError : null;
            private set
            {
                _lastCommandError = value;
                _lastCommandErrorAt = string.IsNullOrEmpty(value) ? -999f : Time.realtimeSinceStartup;
            }
        }

        /// <summary>电子战槽当前形态：0 = 电磁干扰，1 = 主动探测。H 短按切换，N/T 触发时同步。</summary>
        public int ElectronicFormIndex { get; private set; }
        /// <summary>武器槽当前炮种；按当前操舰实际炮座归一，Z 短按切换。</summary>
        public WeaponKind? SelectedWeapon { get; private set; }
        /// <summary>僚机槽当前类型序号（按 BattleHudData.WingmanForms 顺序），V 短按切换。</summary>
        public int WingmanFormIndex { get; private set; }

        /// <summary>多形态槽的长按进度 0..1，HUD 画进度条用。</summary>
        public float ElectronicHold01 => _electronicKey.Progress(Time.unscaledTime);
        public float WeaponHold01 => _weaponKey.Progress(Time.unscaledTime);
        public float WingmanHold01 => _wingmanKey.Progress(Time.unscaledTime);

        public const float LongPressSeconds = HoldGesture.LongPressSeconds;

        private ShipSnapshot _player;
        private CampaignFacade _facade; // Tick 时缓存，供离散输入（锁定/能量档）提交命令
        private int _thrustStep;
        // 推力档位按分队分别记住：切到别的主舰再切回来时，上一艘舰的推进状态要保留。
        private readonly int[] _thrustStepBySquad = new int[BattleRules.MaxSquads];
        private readonly float[] _thrustBySquad = new float[BattleRules.MaxSquads];
        private bool _assist = true;
        private AssistMode? _pendingAssistMode;
        private int _pendingAssistTick;
        private HoldGesture _electronicKey;
        private HoldGesture _weaponKey;
        private HoldGesture _wingmanKey;

        // 物理步确认前按最后一条已接受请求判断，避免 Update 快于 FixedUpdate 时漏取消。
        private AssistMode CurrentAssistMode
        {
            get
            {
                BattleSnapshot snap = _facade != null ? _facade.ReadBattleSnapshot() : null;
                if (_pendingAssistMode.HasValue && snap != null && snap.Clock.Tick > _pendingAssistTick)
                    _pendingAssistMode = null;
                if (_pendingAssistMode.HasValue) return _pendingAssistMode.Value;
                ShipSnapshot player = snap != null ? FindFlagship(snap, CurrentSquadIndex) : _player;
                return player != null ? player.AssistMode : AssistMode.Off;
            }
        }

        /// <summary>由场景总控写入技能入口的即时错误提示，HUD 统一从 LastCommandError 读。</summary>
        public void SetCommandError(string message)
        {
            LastCommandError = message;
        }

        /// <summary>由场景总控在接管 / 释放僚机时切换输入目标，并清掉上一艘舰的本地状态。</summary>
        public void SetControlledWingman(EntityId leaderId)
        {
            ControlledWingmanId = leaderId;
            _pendingAssistMode = null;
            if (leaderId.IsEmpty) RestoreSquadThrust();
            else
            {
                _thrustStep = 0;
                ThrustSetpoint = 0f;
            }
            LockedTargetId = new EntityId();
            ManualAimActive = false;
            LastCommandError = null;
            SelectedWeapon = null;
            ResetGestures();
            if (!leaderId.IsEmpty) PlayerShipId = leaderId;
            else PlayerShipId = new EntityId();
        }

        public void ResetFor(BattleStartSpec spec)
        {
            PlayerShipId = new EntityId();
            HasPlayer = false;
            ControlledWingmanId = new EntityId();
            CurrentSquadIndex = 0;
            _thrustStep = 0;
            ThrustSetpoint = 0f;
            for (int i = 0; i < _thrustStepBySquad.Length; i++)
            {
                _thrustStepBySquad[i] = 0;
                _thrustBySquad[i] = 0f;
            }
            _assist = true;
            FlightAssist = true;
            LockedTargetId = new EntityId();
            PowerMode = PowerPreset.Balanced;
            ManualAimActive = false;
            AssistRequested = AssistMode.Off;
            _pendingAssistMode = null;
            _pendingAssistTick = 0;
            LastCommandError = null;
            ElectronicFormIndex = 0;
            SelectedWeapon = null;
            WingmanFormIndex = 0;
            ResetGestures();
            _player = null;
        }

        /// <summary>离散输入放 Update（按一下只触发一次）。</summary>
        private void Update()
        {
            var controller = BattleSceneController.Instance;
            if (controller == null || controller.ResultShown) return;
            // 1/2/3/4：切换操作分队（combat-controls.md §2，2026-11-30）。
            if (Input.GetKeyDown(KeyCode.Alpha1)) SelectSquad(0);
            if (Input.GetKeyDown(KeyCode.Alpha2)) SelectSquad(1);
            if (Input.GetKeyDown(KeyCode.Alpha3)) SelectSquad(2);
            if (Input.GetKeyDown(KeyCode.Alpha4)) SelectSquad(3);
            if (!controller.ControlsActive)
            {
                ResetGestures();
                return;
            }

            // 多形态槽手势：短按切换形态，长按释放当前形态（0.8 s 阈值防误触）。
            float now = Time.unscaledTime;
            int electronic = _electronicKey.Step(Input.GetKeyDown(KeyCode.H), Input.GetKey(KeyCode.H),
                Input.GetKeyUp(KeyCode.H), now);
            if (electronic == 1) ElectronicFormIndex = 1 - ElectronicFormIndex;
            else if (electronic == 2) TriggerElectronicShown();

            int weapon = _weaponKey.Step(Input.GetKeyDown(KeyCode.Z), Input.GetKey(KeyCode.Z),
                Input.GetKeyUp(KeyCode.Z), now);
            if (weapon == 1) CycleWeapon();

            // V：短按切换僚机类型，长按执行当前类型的部署 / 接管 / 释放。
            int wingman = _wingmanKey.Step(Input.GetKeyDown(KeyCode.V), Input.GetKey(KeyCode.V),
                Input.GetKeyUp(KeyCode.V), now);
            if (wingman == 1) CycleWingmanType();
            else if (wingman == 2)
            {
                // 不 return：同帧其它离散按键（推力/锁定/对抗）仍应处理，
                // 否则 V 长按触发那一帧会静默吞掉玩家同时按下的键。
                controller.HandleSkillKey();
            }

            if (Input.GetKeyDown(KeyCode.Space))
            {
                // 档位循环本身就是一次推力指令：先取消导航/辅助，再换档，本步的手动推力才不会被覆盖。
                CycleThrust();
                CancelNavForManualInput();
                CancelAssistForManualInput();
            }
            if (Input.GetKeyDown(KeyCode.F))
            {
                _assist = !_assist;
                // 辅助的方向控制依赖飞控把残余角速度收干净，关掉飞控后两者会互相打架，
                // 所以关飞控时一并把正在跑的辅助取消。
                if (!_assist) CancelAssistForManualInput();
            }
            if (Input.GetKeyDown(KeyCode.G)) ToggleAssist(AssistMode.AlignVelocity);
            if (Input.GetKeyDown(KeyCode.X)) ToggleAssist(AssistMode.Brake);
            if (Input.GetKeyDown(KeyCode.Tab)) ToggleLock();
            // 能源四档让位给分队切换，改 F1/F2/F3/F4（辅助档；F4 = 防御档）。
            if (Input.GetKeyDown(KeyCode.F1)) SendPower(PowerPreset.Navigation);
            if (Input.GetKeyDown(KeyCode.F2)) SendPower(PowerPreset.Balanced);
            if (Input.GetKeyDown(KeyCode.F3)) SendPower(PowerPreset.Engagement);
            if (Input.GetKeyDown(KeyCode.F4)) SendPower(PowerPreset.Defense);
            // C：护航距离三档循环（2.5 / 5 / 12 km），只改编队槽位，不占核心五键。
            if (Input.GetKeyDown(KeyCode.C) && _facade != null) _facade.CycleEscortDistance();
            // 对抗措施：B 热诱弹，N 电磁干扰，T 主动探测开关（直按键保留，同时同步电子槽形态）。
            if (Input.GetKeyDown(KeyCode.B)) ActivateCountermeasure(BattleHudData.HeatFlare);
            if (Input.GetKeyDown(KeyCode.N))
            {
                ElectronicFormIndex = 0;
                ActivateCountermeasure(BattleHudData.Jam);
            }
            if (Input.GetKeyDown(KeyCode.T))
            {
                ElectronicFormIndex = 1;
                ToggleActiveSensor();
            }
        }

        private void ResetGestures()
        {
            _electronicKey.Reset();
            _weaponKey.Reset();
            _wingmanKey.Reset();
        }

        /// <summary>H 长按：释放电子战槽当前显示的形态（与 N/T 走同一入口）。</summary>
        private void TriggerElectronicShown()
        {
            if (ElectronicFormIndex == 0) ActivateCountermeasure(BattleHudData.Jam);
            else ToggleActiveSensor();
        }

        /// <summary>Z 短按：在武器槽固定三形态（主炮 → 镭射炮 → 制导炮弹）间循环；没装的形态仍可切到，由界面灰调。</summary>
        private void CycleWeapon()
        {
            WeaponKind[] forms = BattleHudData.WeaponForms(_player);
            if (forms.Length == 0)
            {
                LastCommandError = BattleHudData.DisabledText("WEAPON_NONE");
                return;
            }
            int current = SelectedWeapon.HasValue ? System.Array.IndexOf(forms, SelectedWeapon.Value) : -1;
            if (current < 0) current = 0;
            SelectedWeapon = forms[(current + 1) % forms.Length];
            LastCommandError = null;
        }

        /// <summary>V 短按：在数据驱动的僚机类型间循环（当前只有一种时只提示不切换）。</summary>
        private void CycleWingmanType()
        {
            BattleSceneController controller = BattleSceneController.Instance;
            BattleSnapshot snapshot = controller != null ? controller.Snapshot : null;
            string[] forms = BattleHudData.WingmanForms(snapshot, PlayerShipId);
            if (forms.Length <= 1)
            {
                LastCommandError = BattleHudData.DisabledText("WINGMAN_ONLY_ONE");
                return;
            }
            WingmanFormIndex = (WingmanFormIndex + 1) % forms.Length;
            LastCommandError = null;
        }

        /// <summary>Z 长按：按住即开火（等效左键，支持光束蓄力）。</summary>
        private bool WeaponKeyFireHeld()
            => _weaponKey.Down && _weaponKey.LongFired && Input.GetKey(KeyCode.Z);

        private void ActivateCountermeasure(string definitionId)
        {
            if (!HasPlayer || _facade == null) return;
            Submit(new ActivateCountermeasureCommand
            {
                ShipId = PlayerShipId,
                DefinitionId = definitionId
            });
        }

        private void ToggleActiveSensor()
        {
            if (!HasPlayer || _facade == null) return;
            SensorMode next = _player != null && _player.SensorMode == SensorMode.Active
                ? SensorMode.Normal
                : SensorMode.Active;
            Submit(new SetSensorModeCommand
            {
                ShipId = PlayerShipId,
                Mode = next
            });
        }

        /// <summary>
        /// 切换操作分队。锁定、炮种等本地状态清空；推力档位按分队各自保留，
        /// 切回之前操控过的主舰时恢复它当时的推进档位。
        /// </summary>
        public void SelectSquad(int squadIndex)
        {
            if (CurrentSquadIndex == squadIndex) return;
            BattleSnapshot snapshot = _facade != null ? _facade.ReadBattleSnapshot() : null;
            if (snapshot == null || FindFlagship(snapshot, squadIndex) == null)
            {
                LastCommandError = "该分队没有存活主舰";
                return;
            }
            SaveSquadThrust();
            _pendingAssistMode = null;
            CurrentSquadIndex = squadIndex;
            RestoreSquadThrust();
            LockedTargetId = new EntityId();
            SelectedWeapon = null;
            WingmanFormIndex = 0;
            ResetGestures();
            FindPlayer(snapshot);
            LastCommandError = null;
        }

        private bool HasThrustSlot => ControlledWingmanId.IsEmpty &&
            CurrentSquadIndex >= 0 && CurrentSquadIndex < _thrustStepBySquad.Length;

        private void SaveSquadThrust()
        {
            if (!HasThrustSlot) return;
            _thrustStepBySquad[CurrentSquadIndex] = _thrustStep;
            _thrustBySquad[CurrentSquadIndex] = ThrustSetpoint;
        }

        private void RestoreSquadThrust()
        {
            if (CurrentSquadIndex < 0 || CurrentSquadIndex >= _thrustStepBySquad.Length)
            {
                _thrustStep = 0;
                ThrustSetpoint = 0f;
                return;
            }
            _thrustStep = _thrustStepBySquad[CurrentSquadIndex];
            ThrustSetpoint = _thrustBySquad[CurrentSquadIndex];
        }

        /// <summary>持续输入放 FixedUpdate（每 tick 提交一次当前状态）。</summary>
        public void Tick(CampaignFacade facade, BattleSnapshot snap)
        {
            if (facade == null || snap == null) return;
            BindSnapshot(facade, snap);
            if (!HasPlayer || _player == null) return;

            var controller = BattleSceneController.Instance;
            bool controls = controller != null && controller.ControlsActive;

            // 手动接管：玩家真的在给姿态/反推输入时，先取消导航与辅助，再让本步的手动输入生效。
            // 注意这里判的是**按键状态**，不是「本 tick 有没有发 HelmCommand」——
            // 后者每 tick 都成立，拿它当接管信号会让辅助永远开不起来。
            if (controls && (AttitudeHeld() || Input.GetKey(KeyCode.LeftShift)))
            {
                CancelNavForManualInput();
                CancelAssistForManualInput();
            }

            if (!controls)
            {
                // 中心准星释放时停止持续输入；推力档位仍维持已有设定。
                // 已开启的辅助不受影响：辅助由仿真每 tick 自己推进，不依赖这里的输入。
                Submit(new HelmCommand
                {
                    ShipId = PlayerShipId, Thrust = ThrustSetpoint, FlightAssist = _assist
                });
                ManualAimActive = false;
                return;
            }

            // 角加速度输入：按住有效（仿真侧每 tick 清零，飞控负责回正）。
            float pitch = (Input.GetKey(KeyCode.W) ? 1f : 0f) - (Input.GetKey(KeyCode.S) ? 1f : 0f);
            float yaw = (Input.GetKey(KeyCode.D) ? 1f : 0f) - (Input.GetKey(KeyCode.A) ? 1f : 0f);
            float roll = (Input.GetKey(KeyCode.E) ? 1f : 0f) - (Input.GetKey(KeyCode.Q) ? 1f : 0f);

            // 推力：档位 sticky；Shift 反推按住时压到 -0.5，松开回档位（反推不是刹车，§2）。
            float thrust = ThrustSetpoint;
            if (Input.GetKey(KeyCode.LeftShift)) thrust = -0.5f;

            Submit(new HelmCommand
            {
                ShipId = PlayerShipId,
                Thrust = thrust,
                Yaw = Mathf.Clamp(yaw, -1f, 1f),
                Pitch = Mathf.Clamp(pitch, -1f, 1f),
                Roll = Mathf.Clamp(roll, -1f, 1f),
                FlightAssist = _assist
            });

            // 左键 / Z 长按开火：按住即射，装填/射界/能源由仿真把关；
            // OnlyKind 把本次齐射限定在武器槽当前选中的炮种（null 时保持全炮座）。
            bool mouseFire = controller.CanFire && Input.GetMouseButton(0);
            bool keyFire = controller.ControlsActive && WeaponKeyFireHeld();
            if (mouseFire || keyFire)
            {
                Submit(new FireCommand { ShipId = PlayerShipId, OnlyKind = SelectedWeapon });
            }

            // 鼠标瞄准：仅未锁定时发 AimCommand（§2.1）；锁定时仿真自己解提前量。
            ManualAimActive = false;
            if (LockedTargetId.IsEmpty)
            {
                Camera cam = BattleSceneController.Instance != null
                    ? BattleSceneController.Instance.MainCamera : null;
                if (cam != null && TryReticleAimPoint(cam, snap, out Vector3 aimKm))
                {
                    ManualAimActive = true;
                    Submit(new AimCommand
                    {
                        ShipId = PlayerShipId,
                        WorldX = aimKm.x, WorldY = aimKm.y, WorldZ = aimKm.z
                    });
                }
            }
        }

        // ---- 离散动作 ----

        private void CycleThrust()
        {
            _thrustStep = (_thrustStep + 1) % ThrustSteps.Length;
            ThrustSetpoint = ThrustSteps[_thrustStep];
            SaveSquadThrust();
        }

        /// <summary>G / X：同一个键再按一次取消，按另一个键直接切过去。</summary>
        private void ToggleAssist(AssistMode mode)
        {
            if (!HasPlayer) return;
            RequestAssist(CurrentAssistMode == mode ? AssistMode.Off : mode);
        }

        /// <summary>
        /// 请求辅助模式。**开启与切换都把客户端记住的推力档位清零**——辅助期间推力由辅助决定，
        /// 结束时仿真也把档位留在 0；客户端若还记着开辅助之前的高档位，下一次 HelmCommand
        /// 就会把舰重新推起来，「完成后保持零推力」和「下一次空格从低档开始」两条都会破。
        /// </summary>
        private void RequestAssist(AssistMode mode)
        {
            if (!HasPlayer || _facade == null) return;
            BattleSnapshot before = _facade.ReadBattleSnapshot();
            CommandResult result = _facade.SubmitCombatCommand(
                new AssistCommand { ShipId = PlayerShipId, Mode = mode });
            if (!result.Success)
            {
                LastCommandError = result.Error.ToString();
                return;
            }
            _pendingAssistMode = mode;
            _pendingAssistTick = before.Clock.Tick;
            AssistRequested = mode;
            if (mode != AssistMode.Off)
            {
                _thrustStep = 0;
                ThrustSetpoint = 0f;
                SaveSquadThrust();
            }

        }

        /// <summary>
        /// 手动接管：取消当前分队主舰的导航任务（副舰编队保持不受影响）。
        /// **必须在提交本步的手动输入之前调用**——命令按提交顺序生效，反了的话
        /// 取消会把刚写进去的手动操舵清零。
        /// </summary>
        private void CancelNavForManualInput()
        {
            if (!HasPlayer || _facade == null) return;
            if (_player == null || !_player.HasNavTarget) return;
            Submit(new SquadCancelNavigationCommand
            {
                SquadIndex = CurrentSquadIndex,
                ManualOverride = true
            });
        }

        /// <summary>
        /// 手动接管：取消正在跑的辅助。**必须在提交本步的手动输入之前调用**——
        /// 命令按提交顺序生效，反了的话 Off 会把刚写进去的手动推力清零。
        /// </summary>
        private void CancelAssistForManualInput()
        {
            if (!HasPlayer || CurrentAssistMode == AssistMode.Off) return;
            RequestAssist(AssistMode.Off);
        }

        /// <summary>玩家是否按住任一姿态键。按住即视为接管，辅助让位。</summary>
        private static bool AttitudeHeld()
            => Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.S) ||
               Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.D) ||
               Input.GetKey(KeyCode.Q) || Input.GetKey(KeyCode.E);

        private void ToggleLock()
        {
            if (!HasPlayer) return;

            // 已锁定 → 再按一次解除（§2）。
            if (!LockedTargetId.IsEmpty)
            {
                LockedTargetId = new EntityId();
                Submit(new LockTargetCommand { ShipId = PlayerShipId, TargetId = new EntityId() });
                return;
            }

            // 未锁定 → 锁定中心准星下的敌舰（§2.1：中心准星压舰）。中心准星下没有就不锁，提示玩家。
            Camera cam = BattleSceneController.Instance != null
                ? BattleSceneController.Instance.MainCamera : null;
            BattleSnapshot snap = BattleSceneController.Instance != null
                ? BattleSceneController.Instance.Snapshot : null;
            if (cam == null || snap == null || snap.Ships == null) return;

            ShipSnapshot underReticle = PickShipAtReticle(cam, snap);
            if (underReticle == null)
            {
                LastCommandError = "准星下没有敌舰，按 Tab 前先把中心准星对准敌舰";
                return;
            }

            LockedTargetId = underReticle.ShipId;
            Submit(new LockTargetCommand { ShipId = PlayerShipId, TargetId = underReticle.ShipId });
        }

        private void SendPower(PowerPreset preset)
        {
            if (!HasPlayer) return;
            PowerMode = preset;
            PresetShares(preset, out float prop, out float shield, out float weap);
            Submit(new PowerAllocationCommand
            {
                ShipId = PlayerShipId,
                Propulsion = prop, Shield = shield, Weapons = weap, Preset = preset
            });
        }

        // ---- 鼠标 → 世界点（§2.1 的前两条规则）----

        public static bool TryReticleAimPoint(Camera cam, BattleSnapshot snap, out Vector3 aimKm)
        {
            aimKm = Vector3.zero;

            ShipSnapshot ship = PickShipAtReticle(cam, snap);
            if (ship != null)
            {
                aimKm = SimMath.ToWorld(ship.X, ship.Y, ship.Z);
                return true;
            }

            // 空白处：射线与"距相机 200 km、垂直于相机朝向的平面"求交。
            Ray ray = cam.ScreenPointToRay(new Vector3(Screen.width * 0.5f, Screen.height * 0.5f, 0f));
            Vector3 fwd = cam.transform.forward;
            float denom = Vector3.Dot(ray.direction, fwd);
            if (Mathf.Abs(denom) < 1e-4f) return false;

            float t = AimPlaneDistanceKm / denom;
            if (t <= 0f) return false;
            aimKm = ray.origin + ray.direction * t;
            return true;
        }

        /// <summary>
        /// 中心准星下的舰（§2.1 第一条：射线与包围球求交，取沿射线最近者）。
        /// 仅挑敌舰，手动瞄准和 Tab 锁定共用同一规则。
        /// </summary>
        private static ShipSnapshot PickShipAtReticle(Camera cam, BattleSnapshot snap)
        {
            if (snap == null || snap.Ships == null) return null;

            Ray ray = cam.ScreenPointToRay(new Vector3(Screen.width * 0.5f, Screen.height * 0.5f, 0f));
            ShipSnapshot best = null;
            float bestT = float.MaxValue;

            for (int i = 0; i < snap.Ships.Length; i++)
            {
                ShipSnapshot s = snap.Ships[i];
                // 己方舰船不参与准星拾取，防止瞄准点吸附到近处护航舰。
                if (!s.IsAlive || s.IsAlly) continue;
                if (s.Visibility != VisibilityState.Detected || !s.CanLock) continue;

                Vector3 center = SimMath.ToWorld(s.X, s.Y, s.Z);
                Vector3 toCenter = center - ray.origin;
                float along = Vector3.Dot(toCenter, ray.direction);
                if (along < 0f) continue; // 在相机背后

                float closestSq = toCenter.sqrMagnitude - along * along;
                float rSq = PickRadiusKm * PickRadiusKm;
                if (closestSq > rSq) continue;

                float halfChord = Mathf.Sqrt(rSq - closestSq);
                float t = along - halfChord; // 进入点，取最近
                if (t < 0f) t = 0f;
                if (t < bestT)
                {
                    bestT = t;
                    best = s;
                }
            }
            return best;
        }

        // ---- 公共 ----

        internal void BindSnapshot(CampaignFacade facade, BattleSnapshot snapshot)
        {
            _facade = facade;
            FindPlayer(snapshot);
        }

        private void FindPlayer(BattleSnapshot snap)
        {
            // **每次都用当前快照重绑**，不要缓存上一次的 ShipSnapshot：快照是每 tick 新建的
            // 一组对象，缓存住的那个永远停在当时的数值上——辅助模式、锁定目标这些逐帧变化的
            // 字段就读不到了（表现层会一直以为「辅助没开」）。
            if (!ControlledWingmanId.IsEmpty)
            {
                _player = FindShipById(snap, ControlledWingmanId);
                if (_player == null)
                {
                    // 僚机被回收时交由规则层释放控制权，这里只把本地输入退回主舰。
                    ControlledWingmanId = new EntityId();
                    _player = FindFlagship(snap, CurrentSquadIndex);
                }
            }
            else
            {
                _player = FindFlagship(snap, CurrentSquadIndex);
            }
            HasPlayer = _player != null;
            PlayerShipId = HasPlayer ? _player.ShipId : default;
            NormalizeWeaponSelection();
        }

        /// <summary>武器选择跟着当前操舰走：切队 / 接管后若原炮种不存在，回落到这艘舰的第一种炮。</summary>
        private void NormalizeWeaponSelection()
        {
            WeaponKind[] forms = BattleHudData.WeaponForms(_player);
            if (forms.Length == 0)
            {
                SelectedWeapon = null;
                return;
            }
            if (!SelectedWeapon.HasValue || System.Array.IndexOf(forms, SelectedWeapon.Value) < 0)
                SelectedWeapon = forms[0];
        }

        private static ShipSnapshot FindShipById(BattleSnapshot snap, EntityId id)
        {
            if (snap == null || snap.Ships == null) return null;
            for (int i = 0; i < snap.Ships.Length; i++)
                if (snap.Ships[i].ShipId == id && snap.Ships[i].IsAlive) return snap.Ships[i];
            return null;
        }

        /// <summary>
        /// 存活的我方旗舰，限定当前操作分队。找不到返回 null（阵亡 / 快照未就绪）。
        /// </summary>
        private static ShipSnapshot FindFlagship(BattleSnapshot snap, int squadIndex)
        {
            if (snap == null || snap.Ships == null) return null;
            for (int i = 0; i < snap.Ships.Length; i++)
            {
                ShipSnapshot s = snap.Ships[i];
                if (s.IsAlly && s.SquadIndex == squadIndex &&
                    s.Role == SquadRole.Flagship && s.IsAlive) return s;
            }
            return null;
        }

        private void Submit(CombatCommand cmd)
        {
            if (_facade == null) return;
            CommandResult r = _facade.SubmitCombatCommand(cmd);
            if (!r.Success) LastCommandError = r.Error.ToString();
            else if (cmd is FireCommand || cmd is ActivateCountermeasureCommand || cmd is SetSensorModeCommand || cmd is LockTargetCommand)
                LastCommandError = null;
        }

        /// <summary>四档比例，与 CombatShip.ForPreset 保持一致（Presentation 不引用 Domain，两处需同步）。</summary>
        private static void PresetShares(PowerPreset preset, out float prop, out float shield, out float weapons)
        {
            switch (preset)
            {
                case PowerPreset.Navigation:
                    prop = 0.5f; shield = 0.2f; weapons = 0.3f;
                    break;
                case PowerPreset.Defense:
                    prop = 0.2f; shield = 0.5f; weapons = 0.3f;
                    break;
                case PowerPreset.Engagement:
                    prop = 0.2f; shield = 0.3f; weapons = 0.5f;
                    break;
                default: // Balanced / Custom
                    prop = 0.34f; shield = 0.33f; weapons = 0.33f;
                    break;
            }
        }

        private void LateUpdate()
        {
            // 锁定目标失效时同步本地状态（仿真会自动解锁并发 LockLost）。
            if (!LockedTargetId.IsEmpty && _player != null && _player.LockedTargetId.IsEmpty)
            {
                LockedTargetId = new EntityId();
            }
        }
    }
}
