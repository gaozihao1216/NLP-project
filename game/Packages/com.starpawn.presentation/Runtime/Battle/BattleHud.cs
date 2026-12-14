// 灰盒 HUD：OnGUI 直接画，不依赖 UI 资产（uGUI Canvas 以后再换）。
//
// 内容包含战况统计、瞄准标记、辅助状态与结算信息。
//   右下  敌我统计 + 最近被拒命令；其上一行是飞行辅助状态（只在辅助运行时出现）
//   世界标  提前量准星与锁定目标框（世界坐标投影到屏幕）
//   中上  辅助提示（开启 / 切换 / 取消 / 完成，1 s 后消失）与胜负结算
//
// 辅助相关的两处都**只读快照**：状态行读 AssistMode / AssistStage / PropulsionLocked，
// 提示靠辅助状态及结果序号变化判断——不解析事件文案，也不自己记一份状态。

using UnityEngine;
using StarPawn.Combat.Contracts;
using StarPawn.Foundation;

namespace StarPawn.Presentation
{
    public class BattleHud : MonoBehaviour
    {
        /// <summary>辅助提示停留时长（秒）。</summary>
        private const float BannerSeconds = 1f;

        // HUD 准星参数集中在契约里调；不把颜色和厚度散落在 DrawCross 调用点。
        private const float ScreenCrossHalf = 6f;
        private const float AimCrossHalf = 12f;
        private const float LockCrossHalf = 26f;
        private const float CrossThickness = 1f;
        private static readonly Color ScreenCrossColor = new Color(1f, 1f, 1f, 0.9f);
        private static readonly Color AimCrossColor = new Color(1f, 0.96f, 0.62f, 0.95f);
        private static readonly Color LockCrossColor = new Color(1f, 0.25f, 0.2f, 0.95f);

        public BattleSceneController Controller;
        public BattleViewRegistry Registry;
        public BattleInputController Input;

        private BattleSnapshot _snap;

        private GUIStyle _bannerStyle;
        private string _banner;
        private float _bannerUntil;
        private AssistMode _lastAssistMode;
        private long _lastResultVersion;
        /// <summary>HUD 是否见过这一轮辅助处于运行态（用于区分「真在跑」与「开完即结束」）。</summary>
        private bool _assistRunning;

        public void ResetAssistFeedback()
        {
            _lastResultVersion = 0;
            _lastAssistMode = AssistMode.Off;
            _assistRunning = false;
            _banner = null;
        }

        private void Update()
        {
            _snap = Controller != null ? Controller.Snapshot : null;
            TrackAssist(FindFlagship(_snap, Input != null ? Input.CurrentSquadIndex : 0, includeDead: true));
        }

        private void OnGUI()
        {
            if (Controller != null && Controller.MapOpen) return;
            ShipSnapshot player = FindPlayer(_snap);
            if (Controller != null && Controller.ControlsActive)
                DrawCross(Screen.width * 0.5f, Screen.height * 0.5f, ScreenCrossHalf, ScreenCrossColor, null);
            else if (Controller != null && !Controller.ResultShown)
                GUI.Label(new Rect(Screen.width * 0.5f - 100f, Screen.height * 0.5f + 25f, 220f, 24f),
                    "点击继续操控");
            DrawSummary(player);
            DrawSkillUnits();
            DrawWorldMarkers(player);
            DrawAssistBanner();
            if (Controller != null && Controller.IsScoped && Controller.ControlsActive)
                GUI.Label(new Rect(Screen.width * 0.5f + 18f, Screen.height * 0.5f + 18f, 80f, 22f),
                    Controller.ScopeMagnification.ToString("0.0") + "×");

            if (Controller != null && Controller.ResultShown)
            {
                DrawResultBanner();
            }
        }

        // ---- 飞行辅助：状态行与提示 ----

        /// <summary>
        /// 辅助提示：读取快照状态和结束序号，识别开启、切换及每次结束。
        /// 唯一的盲区是「同一 tick 内开完即结束」（静止时开辅助）：那种情况下快照里从头到尾
        /// 都是 Off，通过结束序号变化补一条，而「刚点的是哪一种」只有发起方知道。
        /// </summary>
        private void TrackAssist(ShipSnapshot player)
        {
            AssistMode mode = player != null ? player.AssistMode : AssistMode.Off;
            AssistEndReason reason = player != null ? player.AssistEndReason : AssistEndReason.None;

            if (mode != AssistMode.Off)
            {
                if (!_assistRunning) ShowBanner(AssistName(mode));
                else if (mode != _lastAssistMode) ShowBanner("切换：" + AssistName(mode));
                _assistRunning = true;
            }
            else if (_assistRunning)
            {
                ShowBanner(EndText(_lastAssistMode, reason));
                _assistRunning = false;
            }
            else if (reason != AssistEndReason.None && player != null &&
                     player.AssistResultVersion != _lastResultVersion)
            {
                AssistMode requested = Input != null ? Input.AssistRequested : AssistMode.Off;
                ShowBanner(EndText(requested, reason));
            }

            _lastAssistMode = mode;
            _lastResultVersion = player != null ? player.AssistResultVersion : 0;
        }

        private void ShowBanner(string text)
        {
            _banner = text;
            _bannerUntil = Time.time + BannerSeconds;
        }

        private void DrawAssistBanner()
        {
            if (string.IsNullOrEmpty(_banner) || Time.time >= _bannerUntil) return;
            if (_bannerStyle == null)
            {
                _bannerStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = 14
                };
            }
            GUI.color = new Color(0.72f, 0.9f, 1f);
            GUI.Label(new Rect(Screen.width * 0.5f - 160f, Screen.height * 0.19f, 320f, 24f),
                _banner, _bannerStyle);
            GUI.color = Color.white;
        }

        private static string AssistName(AssistMode mode)
            => mode == AssistMode.AlignVelocity ? "速度对齐" : "自动制动";

        private static string EndText(AssistMode mode, AssistEndReason reason)
        {
            switch (reason)
            {
                case AssistEndReason.Completed:
                    return mode == AssistMode.AlignVelocity ? "速度对齐完成" : "自动制动完成";
                case AssistEndReason.TooSlow:
                    return "速度过低，未对齐";
                case AssistEndReason.Cancelled:
                    return "已取消辅助";
                case AssistEndReason.ShipLost:
                    return "辅助随舰结束";
                case AssistEndReason.BattleEnded:
                    return "战斗结束";
                default:
                    return "辅助结束";
            }
        }

        /// <summary>
        /// 一行辅助状态。空表示没有辅助在跑。
        /// 「等待能源恢复」用 PropulsionLocked 判——减速阶段推进被锁，就是它想推但没电。
        /// </summary>
        private static string AssistStatus(ShipSnapshot p)
        {
            if (p == null || p.AssistMode == AssistMode.Off) return null;
            if (p.AssistMode == AssistMode.AlignVelocity) return "速度对齐中";
            if (p.AssistStage == AssistStage.Braking)
                return p.PropulsionLocked ? "等待能源恢复" : "制动·减速中";
            return "制动·转向中";
        }

        // ---- 右下：战况统计 ----

        private void DrawSummary(ShipSnapshot player)
        {
            if (_snap == null || _snap.Ships == null) return;

            int enemiesAlive = 0, alliesAlive = 0;
            for (int i = 0; i < _snap.Ships.Length; i++)
            {
                ShipSnapshot s = _snap.Ships[i];
                if (!s.IsAlive) continue;
                if (s.IsAlly) alliesAlive++;
                else if (s.Visibility == VisibilityState.Detected) enemiesAlive++;
            }

            // 辅助状态单独一行，压在统计框上方；没有辅助时不占位置。
            string assist = AssistStatus(player);
            if (assist != null)
            {
                GUI.Box(new Rect(Screen.width - 280f, Screen.height - 118f, 270f, 22f),
                    "辅助  " + assist);
            }

            string controlName = Input != null && !Input.ControlledWingmanId.IsEmpty
                ? "僚机领头机" : "分队主舰";
            string sensorName = player != null && player.SensorMode == SensorMode.Active
                ? "主动探测" : "常规探测";
            string text = "操控 " + controlName + "   传感器 " + sensorName +
                "\n我方存活 " + alliesAlive + "   敌舰存活 " + enemiesAlive +
                "\n战斗时间 " + _snap.Clock.Seconds.ToString("0.0") + " s";
            text += "\n对抗 " + CountermeasureLine(player != null ? player.ShipId : default(EntityId));
            if (Input != null && !string.IsNullOrEmpty(Input.LastCommandError))
            {
                text += "\n最近拒绝: " + Input.LastCommandError;
            }
            GUI.Box(new Rect(Screen.width - 280f, Screen.height - 104f, 270f, 94f), text);
        }

        private string CountermeasureLine(EntityId shipId)
        {
            if (_snap == null || _snap.Countermeasures == null || shipId.IsEmpty) return "无";
            string line = "";
            for (int i = 0; i < _snap.Countermeasures.Length; i++)
            {
                var c = _snap.Countermeasures[i];
                if (c == null || c.ShipId != shipId) continue;
                string name = c.Kind == CountermeasureKind.HeatFlare ? "热诱弹"
                    : c.Kind == CountermeasureKind.ElectromagneticJam ? "电磁干扰" : "未知";
                line += (line.Length > 0 ? " / " : "") + name +
                    (c.Active ? " " + (c.Remaining01 * 100f).ToString("0") + "%"
                              : " CD " + (c.Cooldown01 * 100f).ToString("0") + "%");
            }
            return line.Length > 0 ? line : "无";
        }

        /// <summary>
        /// 技能单位小队状态。只展示快照里的权威数据：种类 / 阶段 / 成员数 / CD / 寿命。
        /// </summary>
        private void DrawSkillUnits()
        {
            if (_snap == null || _snap.SkillUnits == null || _snap.SkillUnits.Length == 0) return;

            string text = "技能单位";
            for (int i = 0; i < _snap.SkillUnits.Length; i++)
            {
                var g = _snap.SkillUnits[i];
                text += "\n" + SkillUnitName(g.Kind) + "  " + SkillPhaseName(g.Phase) +
                    "  " + g.MemberCount + " 艘" +
                    "  CD " + (g.Cooldown01 * 100f).ToString("0") + "%" +
                    "  寿命 " + (g.Lifetime01 * 100f).ToString("0") + "%";
                if (!g.TargetId.IsEmpty) text += "  目标 " + g.TargetId;
            }
            GUI.Box(new Rect(Screen.width - 280f, Screen.height - 210f, 270f, 108f), text);
        }

        private static string SkillUnitName(UnitKind kind)
            => kind == UnitKind.PatrolCraft ? "巡逻舰" : kind == UnitKind.Wingman ? "僚机" : "未知";

        private static string SkillPhaseName(SkillUnitPhase phase)
        {
            switch (phase)
            {
                case SkillUnitPhase.Launching: return "部署";
                case SkillUnitPhase.Transit: return "航行";
                case SkillUnitPhase.OnStation: return "驻留";
                case SkillUnitPhase.Engaging: return "接战";
                case SkillUnitPhase.Reforming: return "返航点";
                case SkillUnitPhase.Expired: return "到期";
                case SkillUnitPhase.Destroyed: return "损失";
                default: return "待命";
            }
        }

        // ---- 世界坐标标记 ----

        private void DrawWorldMarkers(ShipSnapshot player)
        {
            if (player == null || Controller == null || Controller.MainCamera == null) return;

            Camera cam = Controller.MainCamera;

            // 提前量准星（仿真解算的 AimPoint）。
            if (player.HasAim)
            {
                Vector3 screen = cam.WorldToScreenPoint(SimMath.ToWorld(player.AimX, player.AimY, player.AimZ));
                if (screen.z > 0f)
                {
                    DrawCross(screen.x, Screen.height - screen.y, AimCrossHalf, AimCrossColor, null);
                }
            }

            // 锁定目标框 + 距离。
            if (!player.LockedTargetId.IsEmpty && Registry != null)
            {
                ShipSnapshot target = Registry.TryGetShipSnapshot(player.LockedTargetId);
                if (target != null && target.IsAlive && target.Visibility == VisibilityState.Detected)
                {
                    Vector3 screen = cam.WorldToScreenPoint(SimMath.ToWorld(target.X, target.Y, target.Z));
                    if (screen.z > 0f)
                    {
                        float dx = target.X - player.X;
                        float dy = target.Y - player.Y;
                        float dz = target.Z - player.Z;
                        float dist = Mathf.Sqrt(dx * dx + dy * dy + dz * dz);
                        DrawCross(screen.x, Screen.height - screen.y, LockCrossHalf, LockCrossColor,
                            target.ShipId + " " + dist.ToString("0") + " km");
                    }
                }
            }
        }

        private static void DrawCross(float sx, float sy, float half, Color c, string label)
        {
            GUI.color = c;
            GUI.Box(new Rect(sx - half, sy - CrossThickness * 0.5f, half * 2f, CrossThickness), "");
            GUI.Box(new Rect(sx - CrossThickness * 0.5f, sy - half, CrossThickness, half * 2f), "");
            if (!string.IsNullOrEmpty(label))
            {
                GUI.Label(new Rect(sx + half + 4f, sy - 10f, 180f, 20f), label);
            }
            GUI.color = Color.white;
        }

        // ---- 中上：胜负横幅 ----

        private void DrawResultBanner()
        {
            BattleResult r = Controller.Result;
            string title = r != null && r.Victory ? "胜  利" : "失  败";
            GUI.color = r != null && r.Victory ? new Color(0.3f, 1f, 0.4f) : new Color(1f, 0.35f, 0.3f);
            GUI.Label(new Rect(Screen.width * 0.5f - 120f, Screen.height * 0.25f, 240f, 60f), title);
            GUI.color = Color.white;
            string msg = Controller.SettleMessage ?? "";
            GUI.Label(new Rect(Screen.width * 0.5f - 180f, Screen.height * 0.25f + 46f, 360f, 24f),
                msg + "   按 Enter 重新开局");
        }

        private ShipSnapshot FindPlayer(BattleSnapshot snap)
        {
            EntityId target = Input != null ? Input.PlayerShipId : default(EntityId);
            if (!target.IsEmpty && snap != null && snap.Ships != null)
            {
                for (int i = 0; i < snap.Ships.Length; i++)
                    if (snap.Ships[i].ShipId == target && snap.Ships[i].IsAlive) return snap.Ships[i];
            }
            return FindFlagship(snap, Input != null ? Input.CurrentSquadIndex : 0, includeDead: false);
        }

        /// <summary>
        /// 当前操作分队的旗舰快照。includeDead=true 时连已阵亡的也算——辅助/导航提示要在
        /// 「随舰结束」那一刻还能读到结束原因，而阵亡的舰不会出现在 HUD 的存活统计里。
        /// </summary>
        private ShipSnapshot FindFlagship(BattleSnapshot snap, int squadIndex, bool includeDead)
        {
            if (snap == null || snap.Ships == null) return null;
            for (int i = 0; i < snap.Ships.Length; i++)
            {
                ShipSnapshot s = snap.Ships[i];
                if (s.IsAlly && s.SquadIndex == squadIndex &&
                    s.Role == SquadRole.Flagship && (includeDead || s.IsAlive)) return s;
            }
            return null;
        }
    }
}
