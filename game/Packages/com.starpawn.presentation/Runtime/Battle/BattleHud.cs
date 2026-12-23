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
using EscortPlan = StarPawn.Fleet.Contracts.EscortPlan;
using ShipOption = StarPawn.Fleet.Contracts.PreBattleShipOption;
using System.Collections.Generic;
using StarPawn.Combat.Contracts;
using StarPawn.Narrative.Contracts;
using StarPawn.Foundation;
using EntityId = StarPawn.Foundation.EntityId;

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
        public BattleInputController Input;

        private BattleSnapshot _snap;

        private GUIStyle _bannerStyle;
        private GUIStyle _storyTitleStyle;
        private GUIStyle _storyBodyStyle;
        private GUIStyle _storyHintStyle;
        private readonly GUIStyle _hitArea = new GUIStyle();
        private Vector2 _preBattleScroll;
        private string _banner;
        private float _bannerUntil;
        private AssistMode _lastAssistMode;
        private long _lastResultVersion;
        /// <summary>HUD 是否见过这一轮辅助处于运行态（用于区分「真在跑」与「开完即结束」）。</summary>
        private bool _assistRunning;

        private readonly BattleSkillBar _skillBar = new BattleSkillBar();

        public void ResetAssistFeedback()
        {
            _lastResultVersion = 0;
            _lastAssistMode = AssistMode.Off;
            _assistRunning = false;
            _banner = null;
        }

        private void Update()
        {
            if (Controller != null && (Controller.StoryVisible || Controller.StarMapVisible)) return;
            _snap = Controller != null ? Controller.Snapshot : null;
            TrackAssist(FindFlagship(_snap, Input != null ? Input.CurrentSquadIndex : 0, includeDead: true));
        }

        private void OnGUI()
        {
            if (Controller == null) return;
            if (Controller.PreBattleVisible)
            {
                DrawPreBattlePanel();
                return;
            }
            _changeSlot = -1;
            if (Controller.StarMapVisible) return;
            if (Controller.StoryVisible)
            {
                DrawStoryPanel();
                return;
            }
            if (Controller.MapOpen) return;
            _snap = Controller != null ? Controller.Snapshot : null;
            ShipSnapshot player = FindPlayer(_snap);
            if (Controller != null && Controller.ControlsActive)
                DrawCross(Screen.width * 0.5f, Screen.height * 0.5f, ScreenCrossHalf, ScreenCrossColor, null);
            else if (Controller != null && !Controller.ResultShown)
                GUI.Label(new Rect(Screen.width * 0.5f - 100f, Screen.height * 0.5f + 25f, 220f, 24f),
                    "点击继续操控");
            DrawSummary(player);
            DrawShipStatus(player);
            DrawBeamStatus(player);
            if (_snap != null && _snap.Phase == BattlePhase.Running)
                _skillBar.Draw(Controller, Input, _snap, player);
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

        // ---- 剧情灰盒面板 ----

        private void EnsureStoryStyles()
        {
            if (_storyTitleStyle != null) return;
            _storyTitleStyle = new GUIStyle(GUI.skin.label) { fontSize = 17, wordWrap = true };
            _storyBodyStyle = new GUIStyle(GUI.skin.label) { fontSize = 14, wordWrap = true };
            _storyHintStyle = new GUIStyle(GUI.skin.label) { fontSize = 11, wordWrap = true };
        }

        private void DrawStoryPanel()
        {
            EnsureStoryStyles();
            GUI.Box(new Rect(0f, 0f, Screen.width, Screen.height), "");
            var story = Controller.Story;
            if (story == null)
            {
                GUI.Label(new Rect(40f, 40f, 400f, 40f), "剧情尚未初始化", _storyTitleStyle);
                return;
            }

            int choiceCount = story.Choices != null ? story.Choices.Length : 0;
            float panelW = Mathf.Min(820f, Screen.width - 40f);
            float panelH = 330f + choiceCount * 42f + (story.IsEnding ? 44f : 0f);
            float left = (Screen.width - panelW) * 0.5f;
            float top = Mathf.Max(18f, (Screen.height - panelH) * 0.5f);
            GUI.Box(new Rect(left, top, panelW, panelH), "");

            GUI.Label(new Rect(left + 24f, top + 16f, panelW - 48f, 28f),
                string.IsNullOrEmpty(story.Chapter) ? "新兵篇" : story.Chapter, _storyTitleStyle);
            GUI.Label(new Rect(left + 24f, top + 48f, panelW - 48f, 24f), story.Speaker ?? "", _storyBodyStyle);
            GUI.Label(new Rect(left + 24f, top + 76f, panelW - 48f, 120f), story.Text ?? "", _storyBodyStyle);

            float y = top + 202f;
            if (!string.IsNullOrEmpty(Controller.StoryMessage))
            {
                GUI.Label(new Rect(left + 24f, y, panelW - 48f, 22f), Controller.StoryMessage, _storyHintStyle);
                y += 24f;
            }
            if (!string.IsNullOrEmpty(Controller.SettleMessage))
            {
                GUI.Label(new Rect(left + 24f, y, panelW - 48f, 22f), Controller.SettleMessage, _storyHintStyle);
                y += 24f;
            }

            if (story.Choices != null)
            {
                for (int i = 0; i < story.Choices.Length; i++)
                {
                    var choice = story.Choices[i];
                    string label = choice.Text ?? choice.Id.ToString();
                    if (!string.IsNullOrEmpty(choice.RequirementHint)) label += "   [" + choice.RequirementHint + "]";
                    var rect = new Rect(left + 24f, y, panelW - 48f, 36f);
                    if (choice.Available)
                    {
                        if (GUI.Button(rect, label)) Controller.ChooseStory(choice.Id.ToString());
                    }
                    else GUI.Box(rect, label + "（条件未满足）");
                    y += 42f;
                }
            }

            if (story.Battle != null && GUI.Button(new Rect(left + 24f, y, panelW - 48f, 36f),
                    "进入战斗（先选择出战舰队，最多 " + story.Battle.MaxAllyShips + " 艘）"))
                Controller.BeginStoryBattle();
            if (story.IsEnding && GUI.Button(new Rect(left + 24f, y + (story.Battle != null ? 42f : 0f),
                    panelW - 48f, 36f), "重开新兵篇（或按 Enter）"))
                Controller.RestartCampaign();

            int credits = Controller.Equipment != null ? Controller.Equipment.Credits : 0;
            int alloy = Controller.Equipment != null ? Controller.Equipment.Alloy : 0;
            int skillPoints = Controller.Equipment != null ? Controller.Equipment.SkillPoints : 0;
            string counters = "";
            if (story.Counters != null)
                foreach (var counter in story.Counters)
                {
                    // 信用点/合金走真实经济，剧情计数只显示进度。
                    if (counter.Id == "credits" || counter.Id == "alloy") continue;
                    counters += counter.Id + " " + counter.Value + "   ";
                }
            GUI.Box(new Rect(left + 24f, top + panelH - 58f, panelW - 48f, 42f),
                "信用点 " + credits + "   合金 " + alloy + "   技能点 " + skillPoints +
                "   剧情计数 " + counters);
        }

        // ---- 战前选舰面板：从武器库自由挑选不超过本场携带上限的出战舰 ----

        private int _changeSlot = -1;
        private GUIStyle _fleetText;
        private static readonly Color Aqua = new Color(.31f,.88f,.96f);
        private static readonly Color Muted = new Color(.62f,.73f,.83f);
        private static readonly Color Edge = new Color(.16f,.28f,.38f);
        private static readonly Color Surface = new Color(.052f,.098f,.155f);
        private static readonly Color Accent = new Color(.065f,.34f,.44f);
        private static readonly Color Gold = new Color(1f,.74f,.35f);

        private void Caption(Rect r, string text, Color color, int size = 13, bool center = false)
        {
            if (_fleetText == null) _fleetText = new GUIStyle(GUI.skin.label)
                { clipping = TextClipping.Clip, wordWrap = false };
            _fleetText.fontSize = size;
            _fleetText.normal.textColor = color;
            _fleetText.alignment = center ? TextAnchor.MiddleCenter : TextAnchor.MiddleLeft;
            GUI.Label(r, text, _fleetText);
        }

        private bool FleetButton(Rect r, string label, bool active = true, bool accent = false, int size = 13)
        {
            bool hover = active && GUI.enabled && r.Contains(Event.current.mousePosition);
            Paint(r, hover ? new Color(.1f,.44f,.55f) : accent && active ? Accent : new Color(.085f,.15f,.22f));
            Frame(r, hover || (active && accent) ? Aqua : Edge, 1);
            Caption(r, label, active ? Color.white : Muted, size, true);
            return active && GUI.Button(r, "", _hitArea);
        }

        private void DrawPreBattlePanel()
        {
            var view = Controller.PreBattle;
            if (view == null)
            {
                if (GUI.Button(new Rect(40,40,160,36), "返回剧情")) Controller.CancelPreBattle();
                return;
            }
            var plan = new EscortPlan(view);
            int change = _changeSlot;
            bool enabled = GUI.enabled;
            if (change >= 0) GUI.enabled = false;
            Paint(new Rect(0,0,Screen.width,Screen.height), new Color(.018f,.036f,.072f,.98f));
            float w = Mathf.Min(1240, Screen.width - 32);
            float x = (Screen.width - w) / 2;
            float y = Mathf.Max(10, (Screen.height - 670) / 2);
            float foot = Mathf.Min(Screen.height - 54, y + 622);
            Caption(new Rect(x,y,w*.5f,34), "舰队编成   /   出击准备", Color.white, 21);
            Caption(new Rect(x+w*.5f,y,w*.5f,34),
                $"出战主舰   {plan.ActiveFlags} / {view.MaxFlagships}       出战舰船   {plan.ActiveShips} / {view.MaxShips}", Aqua, 15, true);
            Paint(new Rect(x,y+42,w,58), Surface);
            Paint(new Rect(x,y+42,3,58), Aqua);
            Caption(new Rect(x+14,y+45,w-24,26),
                $"公共护航舰池     储备  {plan.Reserve}      已分配  {plan.Total-plan.Reserve}      可用总数  {plan.Total}", Aqua, 15);
            Caption(new Rect(x+14,y+70,w-24,24), "点击格子直接设定数量，减员归还公共池。待命保留编成，超出携带上限的护航舰留守。", Muted, 12);
            int columns = w >= 926 ? 4 : w >= 460 ? 2 : 1;
            float h = foot - y - 148;
            const float cardH = 460;
            float contentH = ((plan.Counts.Length + columns - 1) / columns) * (cardH + 10);
            float width = w - (contentH > h ? 20 : 0);
            float cardW = (width - (columns-1)*10) / columns;
            _preBattleScroll = GUI.BeginScrollView(new Rect(x,y+112,w,h), _preBattleScroll,
                new Rect(0,0,width,contentH));
            for (int i=0; i<plan.Counts.Length; i++)
                DrawSquad(plan, i, (i%columns)*(cardW+10), (i/columns)*(cardH+10), cardW, cardH);
            GUI.EndScrollView();
            Caption(new Rect(x,foot-33,w,28), Controller.PreBattleMessage ??
                (plan.Total == 0 ? "暂无可用护航舰" : "三排编队格各容纳 5 艘护航舰，数字表示已分配数量。"), Gold);
            float unit = (w-32)/6;
            if (FleetButton(new Rect(x,foot,unit,38),"返回剧情")) Controller.CancelPreBattle();
            if (FleetButton(new Rect(x+unit+8,foot,unit,38),"平均分配",plan.ActiveFlags>0))
                Controller.SetEscortCounts(plan.Balanced());
            if (FleetButton(new Rect(x+2*(unit+8),foot,unit,38),"全部清空",plan.Total>plan.Reserve))
                Controller.SetEscortCounts(new int[plan.Counts.Length]);
            if (FleetButton(new Rect(x+3*(unit+8),foot,unit,38),"恢复编成")) Controller.RestoreFormation();
            if (FleetButton(new Rect(x+4*(unit+8),foot,2*unit,38), $"确认出击 · {plan.ActiveShips} 艘",plan.ActiveFlags>0,true,15))
                Controller.ConfirmPreBattle();
            GUI.enabled = enabled;
            if (change >= 0) DrawFlagPicker(plan.Flags,change);
        }

        private void DrawSquad(EscortPlan plan, int i, float x, float y, float w, float h)
        {
            var flag = plan.Flags[i];
            bool present = flag != null && flag.IsInFleet && !flag.IsDestroyed;
            bool ready = present && flag.CanDeploy;
            bool active = ready && flag.Selected;
            var accent = active ? Aqua : Muted;
            var card = new Rect(x,y,w,h);
            Paint(card,Surface);
            Frame(card,active ? Aqua : Edge,1);
            Paint(new Rect(x,y,w,3),active ? Aqua : Edge);
            x+=14; w-=28;
            Caption(new Rect(x,y+10,w-78,26), $"0{i+1}   /   舰队",accent,15);
            Caption(new Rect(x+w-78,y+10,78,26),active ? "出战" : present ? "待命" : "空位",accent,13,true);
            Paint(new Rect(x,y+40,w,96),new Color(.027f,.065f,.108f));
            if (flag != null)
            {
                var icon = Controller.Icons?.Ship(new ContentId(flag.DefinitionId),true,BattleIconStyle.Solid);
                if (icon != null)
                {
                    GUI.color = accent;
                    GUI.DrawTexture(new Rect(x+6,y+48,56,56),icon,ScaleMode.ScaleToFit);
                    GUI.color = Color.white;
                }
                float offset = icon != null ? 68 : 8;
                Caption(new Rect(x+offset,y+49,w-offset,27),flag.Name,Color.white,15);
                Caption(new Rect(x+offset,y+76,w-offset,24),flag.ShipClass,Muted,12);
                Caption(new Rect(x+6,y+100,w-12,24),$"{flag.StatusText}   ·   舰体 {flag.HullIntegrity01:P0}",Muted,12);
                Paint(new Rect(x+8,y+125,w-16,4),Edge);
                Paint(new Rect(x+8,y+125,(w-16)*flag.HullIntegrity01,4),flag.HullIntegrity01<.6f ? Gold : Aqua);
            }
            else Caption(new Rect(x,y+40,w,96),"＋   配置主舰",Muted,16,true);
            if (ready && GUI.Button(new Rect(x,y+40,w,96),"",_hitArea)) Controller.TogglePreBattleShip(flag.ShipId);
            if (!present && GUI.Button(new Rect(x,y+40,w,96),"",_hitArea)) _changeSlot=i;
            if (FleetButton(new Rect(x,y+146,w,30),present ? "更换 / 调动主舰" : "选择主舰")) _changeSlot=i;
            int n = plan.Counts[i];
            int max = Mathf.Min(EscortPlan.Limit,n+plan.Reserve);
            Caption(new Rect(x,y+184,w,24),$"护航舰   {n} / {EscortPlan.Limit}      随行 {plan.Deployed[i]}",accent,13);
            int target = n;
            if (FleetButton(new Rect(x,y+214,46,34),"−",n>0,false,20)) target--;
            Caption(new Rect(x+46,y+212,w-92,38),n.ToString("D2"),Color.white,23,true);
            if (FleetButton(new Rect(x+w-46,y+214,46,34),"+",ready && n<max,false,20)) target++;
            float cell=(w-16)/5;
            for (int k=1;k<=EscortPlan.Limit;k++)
            {
                var r=new Rect(x+((k-1)%5)*(cell+4),y+260+((k-1)/5)*29,cell,25);
                bool valid = k<=max && (ready || k<=n);
                bool hover = valid && GUI.enabled && r.Contains(Event.current.mousePosition);
                Paint(r,hover ? Aqua : k<=n ? (active ? Accent : Edge) : new Color(.03f,.07f,.115f));
                Frame(r,k<=n ? accent : Edge,1);
                Caption(r,k.ToString(),hover ? Surface : k<=n ? Color.white : valid ? Muted : Edge,12,true);
                if (valid && GUI.Button(r,"",_hitArea)) target=k;
            }
            if (FleetButton(new Rect(x,y+355,w/2-3,30),"清空",n>0)) target=0;
            if (FleetButton(new Rect(x+w/2+3,y+355,w/2-3,30),"补满",ready && n<max)) target=max;
            if (target!=n)
            {
                var counts=(int[])plan.Counts.Clone();
                counts[i]=target;
                Controller.SetEscortCounts(counts);
            }
            if (FleetButton(new Rect(x,y+402,w,42),!ready ? "暂无可出战主舰" : active ? "已出战 · 点击待命" : "加入出战",ready,active,14))
                Controller.TogglePreBattleShip(flag.ShipId);
        }
        private void DrawFlagPicker(ShipOption[] flags,int slot)
        {
            float w=Mathf.Min(540,Screen.width-32);
            var box=new Rect((Screen.width-w)/2,(Screen.height-320)/2,w,320);
            var e=Event.current;
            if ((e.type==EventType.KeyDown && e.keyCode==KeyCode.Escape) ||
                (e.type==EventType.MouseDown && !box.Contains(e.mousePosition)))
            {
                _changeSlot=-1;
                e.Use();
                return;
            }
            Paint(new Rect(0,0,Screen.width,Screen.height),new Color(.01f,.02f,.04f,.83f));
            Paint(box,Surface);
            Frame(box,Edge,1);
            float x=box.x+18, y=box.y+14;
            var source=flags[slot];
            bool filled=source!=null && source.IsInFleet && !source.IsDestroyed;
            Caption(new Rect(x,y,w-36,30),$"舰队 {slot+1}   /   选择主舰",Aqua,18);
            Caption(new Rect(x,y+32,w-36,24),"主舰可直接互换，护航编成保留在原舰队。",Muted);
            float width=(w-46)/2;
            for(int i=0;i<flags.Length;i++)
            {
                var other=flags[i];
                bool occupied=other!=null && other.IsInFleet && !other.IsDestroyed;
                var r=new Rect(x+(i%2)*(width+10),y+68+(i/2)*85,width,76);
                string action=i==slot ? "当前舰队" : filled && occupied ? "交换主舰" :
                    occupied ? "调入主舰" : filled ? "调往空位" : "空位";
                if (FleetButton(r,$"舰队 {i+1}   ·   {action}\n{(occupied ? other.Name : "未配置")}",
                    i!=slot && (filled || occupied),i!=slot && (filled || occupied)))
                {
                    _changeSlot=-1;
                    Controller.AssignPreBattleSquad(filled ? source.ShipId : other.ShipId,filled ? i : slot);
                    return;
                }
            }
            if (FleetButton(new Rect(x,y+246,w-36,38),"取消   Esc")) _changeSlot=-1;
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

            int contacts = 0, alliesAlive = 0;
            for (int i = 0; i < _snap.Ships.Length; i++)
            {
                ShipSnapshot s = _snap.Ships[i];
                if (!s.IsAlive) continue;
                if (s.IsAlly) alliesAlive++;
            }
            if (_snap.PlayerContacts != null)
                foreach (var contact in _snap.PlayerContacts)
                    if (contact.Visibility == VisibilityState.Detected) contacts++;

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
                "\n我方存活 " + alliesAlive + "   当前发现 " + contacts +
                "\n" + (Controller.BattleSpec?.Title ?? "战斗时间") + "  " + _snap.Clock.Seconds.ToString("0.0") + " s";
            if (Input != null && !string.IsNullOrEmpty(Input.LastCommandError))
            {
                text += "\n最近拒绝: " + Input.LastCommandError;
            }
            GUI.Box(new Rect(Screen.width - 280f, Screen.height - 104f, 270f, 94f), text);
        }

        private GUIStyle _statusHpStyle;
        private GUIStyle _speedUnitStyle;
        private GUIStyle _speedValStyle;

        private void DrawShipStatus(ShipSnapshot player)
        {
            if (player == null || Controller == null) return;
            const float panelW = 300f, panelH = 176f;
            float x = 10f, y = Screen.height - panelH - 8f;
            GUI.Box(new Rect(x, y, panelW, panelH), "");
            bool flagship = player.Role == SquadRole.Flagship;
            float integrity = Mathf.Clamp01(player.Health01);
            bool iconsVisible = Controller.IconVisibility.ShowHudIcons(Controller.BuildIconContext());

            // 血量标识：耐久数字居中在条区上方；下方按舰型剪影（Solid）水平居中放大，左半按血量占比填充、右半留空。
            string hp = player.MaxHull > 0f
                ? player.Hull.ToString("0") + " / " + player.MaxHull.ToString("0")
                : integrity.ToString("P0");
            if (_statusHpStyle == null)
                _statusHpStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter };
            GUI.Label(new Rect(x + 10f, y + 4f, 190f, 18f), hp, _statusHpStyle);

            var silhouette = new Rect(x + 10f, y + 22f, 190f, 84f);
            if (iconsVisible)
            {
                string shipId = BattleIconIds.ResolveShipId(player.DefinitionId, flagship, player.UnitKind);
                Texture2D solid = Controller.Icons.Ship(player.DefinitionId, flagship, player.UnitKind, BattleIconStyle.Solid);
                // 裁掉图标四周留白，按舰体自身比例拉长到条区宽度（最高撑满 84），居中于图标区。
                Rect uv = ShipSilhouetteUv(shipId);
                float aspect = uv.width / uv.height;
                float drawW = silhouette.width, drawH = drawW / aspect;
                if (drawH > silhouette.height)
                {
                    drawH = silhouette.height;
                    drawW = drawH * aspect;
                }
                var body = new Rect(silhouette.x + (silhouette.width - drawW) * 0.5f,
                    silhouette.y + (silhouette.height - drawH) * 0.5f, drawW, drawH);
                GUI.color = new Color(0.3f, 0.36f, 0.42f);
                GUI.DrawTextureWithTexCoords(body, solid, uv);
                if (integrity > 0f)
                {
                    GUI.color = integrity < 0.25f ? new Color(1f, 0.3f, 0.2f) :
                        integrity < 0.6f ? new Color(1f, 0.8f, 0.35f) : new Color(0.4f, 0.87f, 0.58f);
                    GUI.DrawTextureWithTexCoords(
                        new Rect(body.x, body.y, body.width * integrity, body.height),
                        solid, new Rect(uv.x, uv.y, uv.width * integrity, uv.height));
                }
                GUI.color = Color.white;
            }

            // 图标下方四条：护盾份额 / 护盾缓冲 / 攻击份额 / 推进份额，每条左侧带文本说明。
            ResolvePowerShares(player, out float shieldShare, out float weaponShare, out float propulsionShare);
            float rowsTop = y + 108f;
            const float rowStep = 16f, barW = 156f;
            DrawLabeledBar(x + 10f, rowsTop, "护盾", barW, player.HasShield ? shieldShare : 0f, new Color(0.38f, 0.72f, 1f));
            Color bufferColor = player.ShieldBroken
                ? Color.Lerp(new Color(1f, 0.24f, 0.2f), new Color(1f, 0.62f, 0.56f),
                    0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 10f))
                : new Color(0.38f, 0.86f, 0.58f);
            DrawLabeledBar(x + 10f, rowsTop + rowStep, "缓冲", barW,
                player.HasShield ? (player.ShieldBroken ? 1f : Mathf.Clamp01(player.Buffer01)) : 0f, bufferColor);
            DrawLabeledBar(x + 10f, rowsTop + rowStep * 2f, "攻击", barW, weaponShare, new Color(0.38f, 0.72f, 1f));
            DrawLabeledBar(x + 10f, rowsTop + rowStep * 3f, "推进", barW, propulsionShare, new Color(0.38f, 0.72f, 1f));

            // 右侧：竖直速度刻度拉伸到接近整栏高度 + 指针（按本舰最大航速自适应）；顶部火焰个数表示推进档位，反向异色。
            float gaugeX = x + 252f, gaugeTop = y + 22f, gaugeBottom = y + 166f;
            Paint(new Rect(gaugeX - 1f, gaugeTop, 2f, gaugeBottom - gaugeTop), new Color(0.42f, 0.52f, 0.62f));
            for (int i = 0; i <= 4; i++)
            {
                float ty = gaugeBottom - (gaugeBottom - gaugeTop) * (i / 4f);
                float half = i == 0 || i == 4 ? 10f : (i == 2 ? 9f : 7f);
                Paint(new Rect(gaugeX - half, ty - 1f, half * 2f, 2f), new Color(0.62f, 0.72f, 0.82f));
            }
            float maxSpeed = player.MaxSpeedKps > 0f ? player.MaxSpeedKps : 8f;
            float speed01 = Mathf.Clamp01(player.Speed / maxSpeed);
            float py = gaugeBottom - (gaugeBottom - gaugeTop) * speed01;
            Paint(new Rect(gaugeX - 11f, py - 1.5f, 23f, 3f), new Color(1f, 0.9f, 0.55f));
            Paint(new Rect(gaugeX + 9f, py - 4f, 4f, 8f), new Color(1f, 0.9f, 0.55f));

            // 刻度线上方右侧的单位，以及指针右侧的当前速度数值（不带单位，与指针同高跟随）。
            if (_speedUnitStyle == null)
            {
                _speedUnitStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleRight, fontSize = 10 };
                _speedValStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleLeft, fontSize = 10 };
            }
            GUI.color = new Color(0.72f, 0.82f, 0.9f);
            GUI.Label(new Rect(x + 256f, y + 2f, 40f, 14f), "km/s", _speedUnitStyle);
            GUI.color = new Color(1f, 0.9f, 0.55f);
            GUI.Label(new Rect(gaugeX + 15f, py - 7f, 30f, 14f), player.Speed.ToString("0.00"), _speedValStyle);
            GUI.color = Color.white;

            if (Controller.Icons != null)
            {
                float thrust = player.ThrustSetpoint;
                bool reverse = thrust < 0f;
                int flames = 0;
                if (Mathf.Abs(thrust) > 0.01f)
                {
                    float mag = Mathf.Abs(thrust);
                    flames = reverse ? (mag <= 0.25f ? 1 : 2) : (mag <= 0.333f ? 1 : (mag <= 0.666f ? 2 : 3));
                }
                Texture2D flame = Controller.Icons.Resolve(BattleIconIds.SignalThermal, BattleIconIds.SignalThermal);
                GUI.color = reverse ? new Color(0.42f, 0.82f, 1f) : new Color(1f, 0.55f, 0.22f);
                for (int i = 0; i < flames; i++)
                    GUI.DrawTexture(new Rect(x + 205f + i * 17f, y + 2f, 16f, 16f), flame);
                GUI.color = Color.white;
            }
        }

        /// <summary>舰型剪影在 64×64 图标里的有效区域（UV，v 向上）：各舰型宽均 52，高度按舰型不同。</summary>
        private static Rect ShipSilhouetteUv(string shipId)
        {
            float yMin, yMax;
            switch (shipId)
            {
                case BattleIconIds.Cruiser: yMin = 23.22f; yMax = 40.78f; break;
                case BattleIconIds.Destroyer: yMin = 25.27f; yMax = 38.73f; break;
                case BattleIconIds.Patrol: yMin = 24.97f; yMax = 39.03f; break;
                case BattleIconIds.Wingman: yMin = 20.10f; yMax = 43.90f; break;
                default: yMin = 23.02f; yMax = 40.98f; break;
            }
            return new Rect(6f / 64f, 1f - yMax / 64f, 52f / 64f, (yMax - yMin) / 64f);
        }

        private void DrawLabeledBar(float x, float y, string label, float barW, float fill, Color color)
        {
            Color prev = GUI.color;
            GUI.color = new Color(0.75f, 0.83f, 0.9f);
            GUI.Label(new Rect(x, y, 32f, 16f), label);
            GUI.color = prev;
            DrawBar(new Rect(x + 34f, y + 4f, barW, 8f), fill, color);
        }

        private static void DrawBar(Rect rect, float fill, Color color)
        {
            Paint(rect, new Color(0.12f, 0.17f, 0.24f, 0.95f));
            float amount = Mathf.Clamp01(fill);
            if (amount > 0f)
                Paint(new Rect(rect.x, rect.y, rect.width * amount, rect.height), color);
            Frame(rect, new Color(0.28f, 0.38f, 0.5f), 1f);
        }

        /// <summary>读取能源三路份额；旧快照未填（全 0）时按 PowerMode 预设回退。</summary>
        private static void ResolvePowerShares(ShipSnapshot p, out float shield, out float weapons, out float propulsion)
        {
            shield = Mathf.Clamp01(p.PowerShield);
            weapons = Mathf.Clamp01(p.PowerWeapons);
            propulsion = Mathf.Clamp01(p.PowerPropulsion);
            if (shield + weapons + propulsion > 0.001f) return;
            switch (p.PowerMode)
            {
                case PowerPreset.Navigation: propulsion = 0.5f; shield = 0.2f; weapons = 0.3f; break;
                case PowerPreset.Defense: propulsion = 0.2f; shield = 0.5f; weapons = 0.3f; break;
                case PowerPreset.Engagement: propulsion = 0.2f; shield = 0.3f; weapons = 0.5f; break;
                default: propulsion = 0.34f; shield = 0.33f; weapons = 0.33f; break;
            }
        }

        private static void DrawBeamStatus(ShipSnapshot player)
        {
            if (player?.Turrets == null) return;
            int row = 0;
            foreach (var turret in player.Turrets)
            {
                if (turret.Kind != WeaponKind.Beam) continue;
                string state;
                if (!turret.Loaded) state = "冷却 " + turret.Reload01.ToString("P0");
                else if (turret.RequiresLock) state = "Tab 锁定目标";
                else if (!turret.HasAim) state = "超出射程";
                else if (!turret.InArc) state = "目标在射界外";
                else if (turret.Obstructed) state = "光束路径受遮挡";
                else if (turret.Charge01 >= 1f && !turret.HasShotEnergy) state = "蓄满 · 能源不足";
                else if (turret.Charge01 > 0f) state = "蓄力 " + turret.Charge01.ToString("P0");
                else state = "按住左键蓄力";
                GUI.Box(new Rect(10f, Screen.height - 217f - row * 25f, 236f, 23f), "光束炮  " + state);
                row++;
            }
        }
        public static void Frame(Rect rect, Color color, float border)
        {
            Paint(new Rect(rect.x, rect.y, rect.width, border), color);
            Paint(new Rect(rect.x, rect.y + rect.height - border, rect.width, border), color);
            Paint(new Rect(rect.x, rect.y, border, rect.height), color);
            Paint(new Rect(rect.x + rect.width - border, rect.y, border, rect.height), color);
        }

        internal static void Paint(Rect rect, Color color)
        {
            GUI.color = color;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = Color.white;
        }

        // ---- 世界坐标标记 ----

        private void DrawWorldMarkers(ShipSnapshot player)
        {
            if (player == null || Controller == null || Controller.MainCamera == null) return;

            Camera cam = Controller.MainCamera;
            BattleIconDisplayContext iconContext = Controller.BuildIconContext();
            if (Controller.IconVisibility.ShowWorldIcons(iconContext))
            {
                if (_snap != null && _snap.Ships != null)
                    foreach (ShipSnapshot ship in _snap.Ships)
                        if (ship != null && ship.IsAlive && ship.IsAlly &&
                            Controller.WorldIconStyles.TryResolveShip(ship, iconContext, out var allyVisual))
                            DrawWorldIcon(cam, new Vec3(ship.X, ship.Y, ship.Z), allyVisual);
                if (_snap != null && _snap.PlayerContacts != null)
                    foreach (PlayerContactSnapshot contact in _snap.PlayerContacts)
                        if (Controller.WorldIconStyles.TryResolveContact(contact, iconContext, out var enemyVisual))
                            DrawWorldIcon(cam, contact.PositionKm, enemyVisual);
            }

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
            if (!player.LockedTargetId.IsEmpty && BattleHudData.TryContact(_snap, player.LockedTargetId, out var target) &&
                target.Visibility == VisibilityState.Detected)
            {
                Vector3 screen = cam.WorldToScreenPoint(SimMath.ToWorld(target.PositionKm));
                if (screen.z > 0f)
                {
                    float dist = Vec3.Distance(target.PositionKm, new Vec3(player.X, player.Y, player.Z));
                    DrawCross(screen.x, Screen.height - screen.y, LockCrossHalf, LockCrossColor,
                        target.ShipId + " " + dist.ToString("0") + " km");
                }
            }
        }

        private void DrawWorldIcon(Camera cam, Vec3 positionKm, BattleIconVisual visual)
        {
            if (!visual.Visible) return;
            Vector3 screen = cam.WorldToScreenPoint(SimMath.ToWorld(positionKm));
            if (screen.z <= 0f) return;
            float size = 26f;
            var rect = new Rect(screen.x - size * 0.5f, Screen.height - screen.y - size * 0.5f, size, size);
            Texture2D texture = Controller.Icons.Resolve(visual.IconId, visual.FallbackIconId, visual.Style);
            GUI.color = visual.Tint;
            GUI.DrawTexture(rect, texture);
            GUI.color = Color.white;
            if (visual.DrawSelectionFrame) Frame(rect, new Color(0.45f, 0.85f, 1f), 2f);
            if (visual.DrawLockFrame) Frame(new Rect(rect.x - 3f, rect.y - 3f, rect.width + 6f, rect.height + 6f), Color.white, 1f);
            DrawChannelBadge(Controller.Icons, rect, visual.Channel);
            if (!visual.ShowHealthBar) return;
            var back = new Rect(rect.x, rect.y + rect.height + 2f, rect.width, 4f);
            Paint(back, new Color(0.12f, 0.16f, 0.2f, 0.85f));
            float health = Mathf.Clamp01(visual.Health01);
            if (health <= 0f) return;
            Color healthColor = health < 0.25f ? new Color(1f, 0.3f, 0.2f) :
                health < 0.6f ? new Color(1f, 0.8f, 0.35f) : new Color(0.4f, 0.87f, 0.58f);
            Paint(new Rect(back.x, back.y, back.width * health, back.height), healthColor);
        }

        // ---- 接触通道角标（世界 / 地图共用）----

        /// <summary>按发现通道给角标配色：光学淡黄、热信号红橙、电磁青蓝。</summary>
        public static Color ChannelTint(DetectionChannel channel)
        {
            switch (channel)
            {
                case DetectionChannel.Optical: return new Color(1f, 0.94f, 0.62f);
                case DetectionChannel.Thermal: return new Color(1f, 0.42f, 0.3f);
                case DetectionChannel.Electromagnetic: return new Color(0.56f, 0.88f, 1f);
                default: return Color.white;
            }
        }

        /// <summary>在图标右下角叠加发现通道徽标（深色底片 + 单色通道图案）。None 不画。</summary>
        public static void DrawChannelBadge(BattleIconCatalog icons, Rect iconRect, DetectionChannel channel, float size = 12f)
        {
            if (icons == null || channel == DetectionChannel.None) return;
            string id = BattleIconIds.ChannelIcon(channel);
            if (string.IsNullOrEmpty(id)) return;
            var badge = new Rect(iconRect.xMax - size * 0.8f, iconRect.yMax - size * 0.8f, size, size);
            Paint(new Rect(badge.x - 1f, badge.y - 1f, badge.width + 2f, badge.height + 2f), new Color(0.04f, 0.08f, 0.14f, 0.9f));
            GUI.color = ChannelTint(channel);
            GUI.DrawTexture(badge, icons.Resolve(id, id));
            GUI.color = Color.white;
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
            string action = Controller.CanReturnToStory ? "按 Enter 返回剧情" : "按 Enter 重新开局";
            GUI.Label(new Rect(Screen.width * 0.5f - 180f, Screen.height * 0.25f + 46f, 360f, 24f),
                msg + "   " + action);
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
