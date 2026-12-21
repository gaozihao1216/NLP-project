// 星图灰盒界面：顶部资源栏 + 左侧航线图 + 右侧任务清单与详情。
//
// 全部用 IMGUI 绘制，不依赖场景资产；打开时由 BattleSceneController 停用相机、
// 隐藏战斗视图并抑制 HUD，所以背景不会透出战场。
//
// 数据只读 StarMapSnapshot：任务是否可用已经由门面按剧情 hub 节点条件算好，
// 这里只负责显示与把点击转成 StartStarMapMission。

using UnityEngine;
using StarPawn.Fleet.Contracts;
using StarPawn.Foundation;
using StarPawn.Navigation.Contracts;

namespace StarPawn.Presentation
{
    public class StarMapDemoView : MonoBehaviour
    {
        private enum MainTab { StarMap, Equipment, Repair, Collection }

        public BattleSceneController Controller;

        private MainTab _tab = MainTab.StarMap;
        private StarPawn.Foundation.EntityId _selectedShip;
        private Vector2 _equipmentScroll;
        private Vector2 _equipmentUpgradeScroll;
        private StarPawn.Foundation.EntityId _selectedRepairShip;
        private Vector2 _repairScroll;
        private MiningMiniGame _mining;
        private float _lastMiningTime;
        private int _miningSeed = 20261218;
        private string _collectFeedback;
        private bool _miningAttackQueued;

        private string _selectedKey;
        private Texture2D _white;
        private Texture2D _background;
        private Texture2D _panelAlt;
        private Texture2D _accent;
        private bool _built;
        private const float ContentTop = 112f;

        private Color _panelColor;
        private Color _panelAltColor;
        private Color _panelDarkColor;
        private Color _accentColor;
        private Color _lineColor;
        private Color _goodColor;
        private Color _warnColor;

        private GUIStyle _titleStyle;
        private GUIStyle _subtitleStyle;
        private GUIStyle _sectionStyle;
        private GUIStyle _labelStyle;
        private GUIStyle _smallStyle;
        private GUIStyle _bodyStyle;
        private GUIStyle _rightStyle;
        private GUIStyle _rightSmallStyle;
        private GUIStyle _centerStyle;
        private GUIStyle _nodeNameStyle;
        private GUIStyle _nodeCurrentStyle;
        private GUIStyle _nodeDimStyle;
        private GUIStyle _cardStyle;
        private GUIStyle _cardSelectedStyle;
        private GUIStyle _cardLockedStyle;
        private GUIStyle _primaryStyle;
        private GUIStyle _warnStyle;
        private GUIStyle _detailTitleStyle;

        private void Update()
        {
            if (_mining == null)
            {
                _miningAttackQueued = false;
                return;
            }
            // 在 Update 里按帧采集左键，避免依赖 OnGUI 各事件的 Input 状态；每次点击排队一次攻击。
            if (!Input.GetMouseButtonDown(0)) return;
            float mouseGuiX = Input.mousePosition.x;
            float mouseGuiY = Screen.height - Input.mousePosition.y;
            var exitRect = new Rect(Screen.width - 158f, 14f, 142f, 34f);
            if (exitRect.Contains(new Vector2(mouseGuiX, mouseGuiY))) return;
            _miningAttackQueued = true;
        }

        private void OnGUI()
        {
            if (Controller == null || !Controller.StarMapVisible) return;
            EnsureBuilt();

            float w = Screen.width, h = Screen.height;
            if (_mining != null)
            {
                DrawMiningFullscreen(w, h);
                return;
            }

            var map = Controller.StarMap;
            GUI.color = Color.white;
            GUI.DrawTexture(new Rect(0f, 0f, w, h), _background);
            if (map == null)
            {
                Fill(new Rect(0f, 0f, w, h), _panelDarkColor);
                GUI.Label(new Rect(24f, 24f, w - 48f, 30f), "星图数据未装配（GameServices.StarMaps 为空）", _titleStyle);
                return;
            }

            DrawTopBar(map, w);
            DrawTabs(w);
            switch (_tab)
            {
                case MainTab.Equipment:
                    DrawEquipmentPage(w, h);
                    break;
                case MainTab.Repair:
                    DrawRepairPage(w, h);
                    break;
                case MainTab.Collection:
                    DrawCollectionPage(w, h);
                    break;
                default:
                    DrawMapPanel(map, w, h);
                    DrawMissionPanel(map, w, h);
                    break;
            }
        }

        // ---- 顶部资源栏 ----

        private void DrawTopBar(StarMapSnapshot map, float w)
        {
            Fill(new Rect(0f, 0f, w, 66f), new Color(0.03f, 0.045f, 0.075f, 1f));
            Fill(new Rect(0f, 65f, w, 2f), _accentColor);

            GUI.Label(new Rect(24f, 10f, w * 0.52f, 30f), map.Title ?? "星图", _titleStyle);
            GUI.Label(new Rect(24f, 40f, w * 0.52f, 20f),
                (map.Subtitle ?? "") + "   ·   星图 " + (map.MapId ?? "-"), _subtitleStyle);

            string stats = "信用点 " + map.Credits + "    军功 " + map.Merit + "    在编舰 " + map.FleetShips;
            GUI.Label(new Rect(w - 384f, 10f, 360f, 24f), stats, _rightStyle);
            GUI.Label(new Rect(w - 384f, 36f, 360f, 20f),
                "当前星系  " + NodeName(map, map.CurrentSystemId.ToString()), _rightSmallStyle);
        }

        // ---- 主界面三页切换 ----

        private void DrawTabs(float w)
        {
            float x = 20f, y = 72f, bw = 150f, bh = 30f, gap = 8f;
            if (GUI.Button(new Rect(x, y, bw, bh), "星图", _tab == MainTab.StarMap ? _cardSelectedStyle : _cardStyle))
                _tab = MainTab.StarMap;
            if (GUI.Button(new Rect(x + (bw + gap), y, bw, bh), "装备升级", _tab == MainTab.Equipment ? _cardSelectedStyle : _cardStyle))
                _tab = MainTab.Equipment;
            if (GUI.Button(new Rect(x + (bw + gap) * 2f, y, bw, bh), "战舰维修", _tab == MainTab.Repair ? _cardSelectedStyle : _cardStyle))
                _tab = MainTab.Repair;
            if (GUI.Button(new Rect(x + (bw + gap) * 3f, y, bw, bh), "资源采集", _tab == MainTab.Collection ? _cardSelectedStyle : _cardStyle))
                _tab = MainTab.Collection;
            GUI.Label(new Rect(x + (bw + gap) * 4f + 12f, y + 6f, w - x - (bw + gap) * 4f - 32f, 20f),
                "主界面 · 星图 / 装备升级 / 战舰维修 / 资源采集", _smallStyle);
        }

        // ---- 装备升级页 ----

        private void DrawEquipmentPage(float w, float h)
        {
            var view = Controller.Equipment;
            float leftW = Mathf.Max(420f, w * 0.40f);
            var left = new Rect(20f, ContentTop, leftW, h - ContentTop - 20f);
            Fill(left, _panelColor);
            Fill(new Rect(left.x, left.y, 3f, left.height), _accentColor);
            GUI.Label(new Rect(left.x + 18f, left.y + 12f, left.width - 36f, 26f), "舰队改装", _sectionStyle);
            GUI.Label(new Rect(left.x + 18f, left.y + 38f, left.width - 36f, 20f),
                view == null ? "信用点 —    合金 —" : "信用点 " + view.Credits + "    合金 " + view.Alloy, _labelStyle);

            if (view == null || view.Ships == null || view.Ships.Length == 0)
            {
                GUI.Label(new Rect(left.x + 18f, left.y + 68f, left.width - 36f, 40f),
                    "没有可改装的舰船。", _bodyStyle);
                return;
            }
            if (!HasShip(view, _selectedShip)) _selectedShip = view.Ships[0].ShipId;

            var list = new Rect(left.x + 12f, left.y + 66f, left.width - 24f, left.height - 80f);
            float rowW = list.width - 18f;
            float contentH = Mathf.Max(list.height, view.Ships.Length * 68f + 8f);
            _equipmentScroll = GUI.BeginScrollView(list, _equipmentScroll, new Rect(0f, 0f, rowW, contentH));
            float rowY = 0f;
            foreach (var ship in view.Ships)
            {
                if (ship == null) continue;
                var row = new Rect(0f, rowY, rowW, 62f);
                bool selected = _selectedShip.Equals(ship.ShipId);
                int leveled, total, currentLevels, maxLevels;
                EquipmentTotals(ship, out leveled, out total, out currentLevels, out maxLevels);
                string shipLabel = EquipmentShipName(ship) +
                    (ship.IsGroup && ship.MemberCount > 0 ? "（" + ship.MemberCount + " 艘）" : "");
                string text = (selected ? "▶ " : "   ") + shipLabel +
                    "\n   分队 " + (ship.SquadIndex + 1) +
                    " · " + RepairRoleText(ship.AssignedRole) +
                    " · 已强化 " + leveled + "/" + total + " 项";
                if (GUI.Button(row, text, selected ? _cardSelectedStyle : _cardStyle))
                    _selectedShip = ship.ShipId;

                var barBg = new Rect(14f, rowY + 54f, rowW - 28f, 4f);
                Fill(barBg, new Color(0.03f, 0.045f, 0.075f, 1f));
                float progress = maxLevels > 0 ? Mathf.Clamp01(currentLevels / (float)maxLevels) : 0f;
                if (progress > 0f)
                    Fill(new Rect(barBg.x, barBg.y, barBg.width * progress, barBg.height), _accentColor);
                rowY += 68f;
            }
            GUI.EndScrollView();

            var right = new Rect(left.x + leftW + 20f, ContentTop,
                w - left.x - leftW - 40f, h - ContentTop - 20f);
            Fill(right, _panelColor);
            Fill(new Rect(right.x, right.y, 3f, right.height), _accentColor);

            var selectedShip = FindShip(view, _selectedShip);
            string selectedLabel = selectedShip != null ? EquipmentShipName(selectedShip) : "-";
            if (selectedShip != null && selectedShip.IsGroup && selectedShip.MemberCount > 0)
                selectedLabel += "（" + selectedShip.MemberCount + " 艘统一升级）";
            GUI.Label(new Rect(right.x + 18f, right.y + 12f, right.width - 36f, 26f),
                "装备改装 · " + selectedLabel, _sectionStyle);
            GUI.Label(new Rect(right.x + 18f, right.y + 38f, right.width - 36f, 20f),
                "信用点 " + view.Credits + "    合金 " + view.Alloy, _labelStyle);

            float y = right.y + 66f;
            if (!string.IsNullOrEmpty(Controller.UpgradeMessage))
            {
                GUI.Label(new Rect(right.x + 18f, y, right.width - 36f, 20f), Controller.UpgradeMessage, _warnStyle);
                y += 24f;
            }
            if (selectedShip == null) return;

            int upgraded, upgradeCount, levelSum, maxLevelSum;
            EquipmentTotals(selectedShip, out upgraded, out upgradeCount, out levelSum, out maxLevelSum);
            GUI.Label(new Rect(right.x + 18f, y, right.width - 36f, 20f),
                "分队 " + (selectedShip.SquadIndex + 1) + " · " + RepairRoleText(selectedShip.AssignedRole) +
                " · 已强化 " + upgraded + "/" + upgradeCount + " 项 · 总等级 " + levelSum + "/" + maxLevelSum,
                _smallStyle);
            y += 22f;
            GUI.Label(new Rect(right.x + 18f, y, right.width - 36f, 20f),
                "升级会消耗合金与信用点，并写入该舰的永久改装等级。", _smallStyle);
            y += 26f;

            if (selectedShip.Upgrades == null || selectedShip.Upgrades.Length == 0)
            {
                GUI.Label(new Rect(right.x + 18f, y, right.width - 36f, 24f), "该舰没有可升级的改装项。", _bodyStyle);
                return;
            }

            var upgradeList = new Rect(right.x + 12f, y, right.width - 24f,
                Mathf.Max(80f, right.y + right.height - y - 12f));
            float upgradeW = upgradeList.width - 18f;
            float upgradeContentH = Mathf.Max(upgradeList.height, selectedShip.Upgrades.Length * 78f + 8f);
            _equipmentUpgradeScroll = GUI.BeginScrollView(upgradeList, _equipmentUpgradeScroll,
                new Rect(0f, 0f, upgradeW, upgradeContentH));
            float upgradeY = 0f;
            foreach (var row in selectedShip.Upgrades)
            {
                if (row == null) continue;
                var card = new Rect(0f, upgradeY, upgradeW, 72f);
                Fill(card, _panelAltColor);
                GUI.Label(new Rect(card.x + 14f, card.y + 8f, card.width - 210f, 20f),
                    row.Name + "   Lv " + row.Level + " / " + row.MaxLevel, _labelStyle);
                int percent = (int)(row.PercentPerLevel * 100f + 0.5f);
                GUI.Label(new Rect(card.x + 14f, card.y + 30f, card.width - 210f, 18f),
                    row.Description + "  每级 " + (row.DimensionId == "control" ? "-" : "+") + percent + "%", _smallStyle);
                string cost = row.NextCost != null
                    ? "合金 " + row.NextCost.Alloy + " · 信用点 " + row.NextCost.Credits
                    : "—";
                GUI.Label(new Rect(card.x + 14f, card.y + 50f, card.width - 210f, 16f), "下一级 " + cost, _smallStyle);

                var button = new Rect(card.width - 190f, card.y + 19f, 176f, 34f);
                if (row.CanUpgrade)
                {
                    if (GUI.Button(button, "升级", _primaryStyle))
                        Controller.UpgradeEquipment(_selectedShip, row.DimensionId);
                }
                else
                {
                    Fill(button, new Color(0.14f, 0.15f, 0.18f, 1f));
                    GUI.Label(button, string.IsNullOrEmpty(row.Reason) ? "不可升级" : row.Reason, _centerStyle);
                }
                upgradeY += 78f;
            }
            GUI.EndScrollView();
        }

        /// <summary>界面显示名：绝不以内部舰船 ID 当名字；没有可读名字时退回角色 + 分队。</summary>
        private static string EquipmentShipName(ShipUpgradeView ship)
        {
            if (ship == null) return "未知舰船";
            string name = ship.ShipName;
            bool internalId = !string.IsNullOrEmpty(name) &&
                (name.StartsWith("ship.", System.StringComparison.Ordinal) ||
                 name.StartsWith("ship_", System.StringComparison.Ordinal));
            if (!string.IsNullOrWhiteSpace(name) && !internalId && name != ship.DefinitionId)
                return name;
            return RepairRoleText(ship.AssignedRole) + "（分队 " + (ship.SquadIndex + 1) + "）";
        }

        private static void EquipmentTotals(ShipUpgradeView ship, out int upgraded,
            out int total, out int currentLevels, out int maxLevels)
        {
            upgraded = 0;
            total = 0;
            currentLevels = 0;
            maxLevels = 0;
            if (ship == null || ship.Upgrades == null) return;
            foreach (var row in ship.Upgrades)
            {
                if (row == null) continue;
                total++;
                if (row.Level > 0) upgraded++;
                currentLevels += row.Level;
                maxLevels += row.MaxLevel;
            }
        }

        private static bool HasShip(EquipmentUpgradeView view, StarPawn.Foundation.EntityId id)
        {
            foreach (var ship in view.Ships)
                if (ship != null && ship.ShipId.Equals(id)) return true;
            return false;
        }

        private static ShipUpgradeView FindShip(EquipmentUpgradeView view, StarPawn.Foundation.EntityId id)
        {
            foreach (var ship in view.Ships)
                if (ship != null && ship.ShipId.Equals(id)) return ship;
            return null;
        }

        // ---- 战舰维修页 ----

        private void DrawRepairPage(float w, float h)
        {
            var view = Controller.Repair;
            float leftW = Mathf.Max(420f, w * 0.40f);
            var left = new Rect(20f, ContentTop, leftW, h - ContentTop - 20f);
            Fill(left, _panelColor);
            Fill(new Rect(left.x, left.y, 3f, left.height), _accentColor);
            GUI.Label(new Rect(left.x + 18f, left.y + 12f, left.width - 36f, 26f), "舰队维修", _sectionStyle);
            GUI.Label(new Rect(left.x + 18f, left.y + 38f, left.width - 36f, 20f),
                view == null ? "合金 —" : "合金 " + view.Alloy, _labelStyle);

            if (view == null || view.Ships == null || view.Ships.Length == 0)
            {
                GUI.Label(new Rect(left.x + 18f, left.y + 68f, left.width - 36f, 40f),
                    "没有可维修的舰船数据。", _bodyStyle);
                return;
            }
            if (!HasRepairShip(view, _selectedRepairShip)) _selectedRepairShip = view.Ships[0].ShipId;

            var list = new Rect(left.x + 12f, left.y + 66f, left.width - 24f, left.height - 80f);
            float rowW = list.width - 18f;
            float contentH = Mathf.Max(list.height, view.Ships.Length * 68f + 8f);
            _repairScroll = GUI.BeginScrollView(list, _repairScroll, new Rect(0f, 0f, rowW, contentH));
            float rowY = 0f;
            foreach (var ship in view.Ships)
            {
                if (ship == null) continue;
                var row = new Rect(0f, rowY, rowW, 62f);
                bool selected = ship.ShipId.Equals(_selectedRepairShip);
                var style = selected ? _cardSelectedStyle : ship.Readiness == ShipReadiness.Destroyed ? _cardLockedStyle : _cardStyle;
                string text = (selected ? "▶ " : "   ") + ship.Name +
                    "\n   分队 " + (ship.SquadIndex + 1) +
                    " · " + RepairRoleText(ship.AssignedRole) +
                    " · HP " + Mathf.RoundToInt(ship.HullIntegrity01 * 100f) + "%" +
                    " · " + RepairStatusText(ship);
                if (GUI.Button(row, text, style)) _selectedRepairShip = ship.ShipId;

                var barBg = new Rect(14f, rowY + 54f, rowW - 28f, 4f);
                Fill(barBg, new Color(0.03f, 0.045f, 0.075f, 1f));
                Color fillColor = ship.Readiness == ShipReadiness.Destroyed
                    ? new Color(0.35f, 0.38f, 0.44f, 1f)
                    : ship.HullIntegrity01 >= 0.999f ? _goodColor : _warnColor;
                Fill(new Rect(barBg.x, barBg.y, barBg.width * Mathf.Clamp01(ship.HullIntegrity01), barBg.height), fillColor);
                rowY += 68f;
            }
            GUI.EndScrollView();

            var right = new Rect(left.x + leftW + 20f, ContentTop,
                w - left.x - leftW - 40f, h - ContentTop - 20f);
            Fill(right, _panelColor);
            Fill(new Rect(right.x, right.y, 3f, right.height), _accentColor);

            var selectedShip = FindRepairShip(view, _selectedRepairShip);
            GUI.Label(new Rect(right.x + 18f, right.y + 12f, right.width - 36f, 26f),
                "维修详情 · " + (selectedShip != null ? selectedShip.Name : "-"), _sectionStyle);
            GUI.Label(new Rect(right.x + 18f, right.y + 40f, right.width - 36f, 20f),
                "合金余额 " + view.Alloy, _labelStyle);

            float y = right.y + 68f;
            if (!string.IsNullOrEmpty(Controller.RepairMessage))
            {
                GUI.Label(new Rect(right.x + 18f, y, right.width - 36f, 20f), Controller.RepairMessage, _warnStyle);
                y += 24f;
            }
            if (selectedShip == null) return;

            GUI.Label(new Rect(right.x + 18f, y, right.width - 36f, 20f),
                selectedShip.DefinitionId + " · " + RepairRoleText(selectedShip.AssignedRole) +
                " · 分队 " + (selectedShip.SquadIndex + 1), _smallStyle);
            y += 22f;
            GUI.Label(new Rect(right.x + 18f, y, right.width - 36f, 20f),
                "状态 " + RepairStatusText(selectedShip), _labelStyle);
            y += 28f;
            GUI.Label(new Rect(right.x + 18f, y, right.width - 36f, 20f),
                "舰体 " + selectedShip.CurrentHull + " / " + selectedShip.MaxHull +
                "  (" + Mathf.RoundToInt(selectedShip.HullIntegrity01 * 100f) + "%)", _labelStyle);
            y += 24f;

            var hullBar = new Rect(right.x + 18f, y, right.width - 36f, 14f);
            Fill(hullBar, new Color(0.03f, 0.045f, 0.075f, 1f));
            Fill(new Rect(hullBar.x, hullBar.y, hullBar.width * Mathf.Clamp01(selectedShip.HullIntegrity01), hullBar.height),
                selectedShip.Readiness == ShipReadiness.Destroyed ? new Color(0.35f, 0.38f, 0.44f, 1f)
                : selectedShip.HullIntegrity01 >= 0.999f ? _goodColor : _warnColor);
            y += 24f;

            GUI.Label(new Rect(right.x + 18f, y, right.width - 36f, 20f),
                "损伤 " + selectedShip.MissingHull + " 点舰体", _labelStyle);
            y += 24f;
            GUI.Label(new Rect(right.x + 18f, y, right.width - 36f, 20f),
                "维修费用：" + (selectedShip.AlloyCost > 0 ? selectedShip.AlloyCost + " 合金" : "—"), _labelStyle);
            y += 30f;

            var button = new Rect(right.x + 18f, y, Mathf.Min(260f, right.width - 36f), 38f);
            if (selectedShip.CanRepair)
            {
                if (GUI.Button(button, "维修（" + selectedShip.AlloyCost + " 合金）", _primaryStyle))
                    Controller.RepairShip(selectedShip.ShipId);
            }
            else
            {
                Fill(button, new Color(0.14f, 0.15f, 0.18f, 1f));
                GUI.Label(button, string.IsNullOrEmpty(selectedShip.Reason) ? "无法维修" : selectedShip.Reason, _centerStyle);
            }
            y += 52f;

            GUI.Label(new Rect(right.x + 18f, y, right.width - 36f, 90f),
                "维修费用按缺失舰体比例计算：每点舰体上限 0.05 合金，向上取整。\n" +
                "满血舰与已击沉舰无法维修；维修完成后舰体恢复 100%，战备状态回到完好。\n" +
                "护航舰的最大舰体按战斗内护航舰体加成计算（驱逐舰舰体 ×2.5）。", _bodyStyle);
        }

        private static bool HasRepairShip(FleetRepairView view, StarPawn.Foundation.EntityId id)
        {
            foreach (var ship in view.Ships)
                if (ship != null && ship.ShipId.Equals(id)) return true;
            return false;
        }

        private static ShipRepairView FindRepairShip(FleetRepairView view, StarPawn.Foundation.EntityId id)
        {
            foreach (var ship in view.Ships)
                if (ship != null && ship.ShipId.Equals(id)) return ship;
            return null;
        }

        private static string RepairRoleText(SquadRole role)
        {
            switch (role)
            {
                case SquadRole.Flagship: return "主舰";
                case SquadRole.Escort: return "护航舰";
                case SquadRole.Scout: return "侦察舰";
                case SquadRole.Carrier: return "载机舰";
                default: return role.ToString();
            }
        }

        private static string RepairStatusText(ShipRepairView ship)
        {
            if (ship.Readiness == ShipReadiness.Destroyed) return "已击沉";
            if (ship.Readiness == ShipReadiness.InRepair) return "维修中";
            if (ship.HullIntegrity01 >= 0.999f) return "完好";
            return ship.Readiness == ShipReadiness.Damaged ? "受损" : "可用";
        }

        // ---- 资源采集页（小游戏占位）----

        private void DrawCollectionPage(float w, float h)
        {
            var view = Controller.Collection;
            var panel = new Rect(20f, ContentTop, w - 40f, h - ContentTop - 20f);
            Fill(panel, _panelColor);
            Fill(new Rect(panel.x, panel.y, 3f, panel.height), _accentColor);
            GUI.Label(new Rect(panel.x + 18f, panel.y + 12f, panel.width - 36f, 26f),
                "资源采集 · 体素矿洞", _sectionStyle);

            if (view == null)
            {
                GUI.Label(new Rect(panel.x + 18f, panel.y + 46f, panel.width - 36f, 40f),
                    "采集服务未装载。", _bodyStyle);
                return;
            }

            float leftW = Mathf.Max(520f, panel.width * 0.62f);
            var game = new Rect(panel.x + 16f, panel.y + 48f, leftW - 16f, panel.height - 64f);
            Fill(game, _panelDarkColor);

            var enter = new Rect(game.x + 24f, game.y + 24f, 240f, 40f);
            if (view.CanCollect)
            {
                if (GUI.Button(enter, "进入矿洞", _primaryStyle)) StartMining();
            }
            else
            {
                Fill(enter, new Color(0.14f, 0.15f, 0.18f, 1f));
                GUI.Label(enter, "本周期矿洞次数已用完", _centerStyle);
            }
            GUI.Label(new Rect(game.x + 24f, game.y + 80f, game.width - 48f, 120f),
                "进入后全屏矿洞，地图很大且始终以机器人为中心。\n" +
                "WASD 移动，无法穿墙；鼠标控制朝向，左键每次点击立即挥出弧形剑气，可高速连点。\n" +
                "靠近洞壁表面矿石会显示采集圈，持续约 1 秒挖完，中途出圈要重挖。\n" +
                "远处甲虫在出生点附近小范围随机游走，靠近后会追人；撞上会爆炸并使生命 -1（共 3 点）。\n" +
                "每场战斗结算后可进入矿洞 1 次；洞内每块矿石都折算合金，能带出多少算多少，生命归零会自动离开矿洞。", _bodyStyle);

            if (!string.IsNullOrEmpty(_collectFeedback))
                GUI.Label(new Rect(game.x + 20f, game.y + game.height - 26f, game.width - 40f, 20f),
                    _collectFeedback, _warnStyle);

            var info = new Rect(game.x + leftW, panel.y + 48f, panel.width - leftW - 32f, panel.height - 64f);
            Fill(info, _panelAltColor);
            GUI.Label(new Rect(info.x + 18f, info.y + 12f, info.width - 36f, 24f), "采集账本", _sectionStyle);
            GUI.Label(new Rect(info.x + 18f, info.y + 44f, info.width - 36f, 20f),
                "每块矿石：合金 " + view.AlloyPerOre, _labelStyle);
            GUI.Label(new Rect(info.x + 18f, info.y + 68f, info.width - 36f, 20f),
                "本周期剩余矿洞：" + view.RemainingSessions + " / " + view.MaxSessionsPerCycle, _labelStyle);
            GUI.Label(new Rect(info.x + 18f, info.y + 92f, info.width - 36f, 20f),
                view.Hint, _smallStyle);
            GUI.Label(new Rect(info.x + 18f, info.y + 126f, info.width - 36f, 140f),
                "当前状态\n" +
                (_mining == null ? "矿洞未进入" : "生命 " + _mining.Health + " · 已挖 " + _mining.OreMined + " · 击杀甲虫 " + _mining.BeetlesKilled) +
                "\n\n战斗结算会推进一个战略周期并重置矿洞次数。", _bodyStyle);
        }

        private void StartMining()
        {
            if (_mining != null) return;
            var begin = Controller.BeginMining();
            if (!begin.Success)
            {
                _collectFeedback = "无法进入矿洞：" + begin.Error;
                return;
            }
            _mining = new MiningMiniGame(_miningSeed++);
            _mining.OnOreMined += HandleOreMined;
            _lastMiningTime = Time.realtimeSinceStartup;
            _miningAttackQueued = false;
            _collectFeedback = null;
        }

        private void StopMining()
        {
            if (_mining == null) return;
            _mining.OnOreMined -= HandleOreMined;
            _mining = null;
            _miningAttackQueued = false;
            _collectFeedback = null;
            Controller.EndMining();
        }

        private void HandleOreMined()
        {
            var result = Controller.CollectAlloy();
            _collectFeedback = result.Success
                ? "矿石已运回，合金入账"
                : "采集失败：" + result.Error + "（仍可继续挖矿）";
        }

        private void HandleMiningGameOver()
        {
            int mined = _mining.OreMined;
            int kills = _mining.BeetlesKilled;
            StopMining();
            _collectFeedback = "生命归零，已自动离开矿洞（本次挖到 " + mined +
                " 块矿，击杀 " + kills + " 只甲虫）";
        }

        private void DrawMiningFullscreen(float w, float h)
        {
            float now = Time.realtimeSinceStartup;
            float dt = now - _lastMiningTime;
            if (Event.current.type == EventType.Repaint)
            {
                _lastMiningTime = now;
                if (dt > 0f && _mining != null)
                {
                    float mx = (Input.GetKey(KeyCode.D) ? 1f : 0f) - (Input.GetKey(KeyCode.A) ? 1f : 0f);
                    float my = (Input.GetKey(KeyCode.S) ? 1f : 0f) - (Input.GetKey(KeyCode.W) ? 1f : 0f);
                    float mouseGuiX = Input.mousePosition.x;
                    float mouseGuiY = Screen.height - Input.mousePosition.y;
                    float aimX = mouseGuiX - w * 0.5f;
                    float aimY = mouseGuiY - h * 0.5f;
                    bool clickAttack = _miningAttackQueued;
                    _miningAttackQueued = false;
                    _mining.Step(Mathf.Min(dt, 0.1f), mx, my, aimX, aimY, clickAttack);
                }
            }
            if (_mining == null) return;
            if (_mining.GameOver)
            {
                HandleMiningGameOver();
                return;
            }

            DrawMiningGame(w, h);

            var exit = new Rect(w - 158f, 14f, 142f, 34f);
            if (GUI.Button(exit, "离开矿洞", _cardStyle))
            {
                StopMining();
                return;
            }
        }

        private void DrawMiningGame(float w, float h)
        {
            Fill(new Rect(0f, 0f, w, h), new Color(0.025f, 0.035f, 0.06f, 1f));

            // 镜头始终以玩家为中心；只绘制屏幕内可见的格子。
            float cell = Mathf.Clamp(Mathf.Min(w / 34f, h / 20f), 16f, 84f);
            float originX = w * 0.5f - _mining.PlayerX * cell;
            float originY = h * 0.5f - _mining.PlayerY * cell;
            int minX = Mathf.Max(0, Mathf.FloorToInt((0f - originX) / cell) - 1);
            int maxX = Mathf.Min(MiningMiniGame.Width - 1, Mathf.FloorToInt((w - originX) / cell) + 1);
            int minY = Mathf.Max(0, Mathf.FloorToInt((0f - originY) / cell) - 1);
            int maxY = Mathf.Min(MiningMiniGame.Height - 1, Mathf.FloorToInt((h - originY) / cell) + 1);
            Color rock = new Color(0.16f, 0.18f, 0.24f, 1f);
            Color floorA = new Color(0.045f, 0.062f, 0.095f, 1f);
            Color floorB = new Color(0.055f, 0.075f, 0.112f, 1f);
            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    var type = _mining.CellAt(x, y);
                    Color color = type == MiningMiniGame.CellType.Rock
                        ? rock
                        : type == MiningMiniGame.CellType.Ore
                            ? _accentColor
                            : (((x + y) & 1) == 0 ? floorA : floorB);
                    Fill(new Rect(originX + x * cell, originY + y * cell, cell + 0.5f, cell + 0.5f), color);
                }
            }

            float px = w * 0.5f;
            float py = h * 0.5f;

            // 采集圈：围绕玩家的虚线圆（按 28 段折线画）
            float radius = _mining.MineRadius * cell;
            for (int i = 0; i < 28; i++)
            {
                float a0 = i / 28f * (float)System.Math.PI * 2f;
                float a1 = (i + 0.62f) / 28f * (float)System.Math.PI * 2f;
                Line(px + (float)System.Math.Cos(a0) * radius, py + (float)System.Math.Sin(a0) * radius,
                    px + (float)System.Math.Cos(a1) * radius, py + (float)System.Math.Sin(a1) * radius,
                    new Color(0.35f, 0.85f, 0.95f, 0.75f));
            }

            foreach (var ore in _mining.Ores)
            {
                if (ore.Progress <= 0f) continue;
                float bx = originX + ore.X * cell;
                float by = originY + ore.Y * cell - 8f;
                Fill(new Rect(bx, by, cell, 5f), new Color(0.08f, 0.09f, 0.12f, 1f));
                Fill(new Rect(bx, by, cell * Mathf.Clamp01(ore.Progress), 5f), _goodColor);
            }

            foreach (var explosion in _mining.Explosions)
            {
                float t = Mathf.Clamp01(explosion.Age / MiningMiniGame.ExplosionDuration);
                float ex = originX + explosion.X * cell;
                float ey = originY + explosion.Y * cell;
                float er = cell * (0.35f + 1.5f * t);
                Color ring = new Color(1f, 0.55f, 0.20f, 1f - t);
                for (int i = 0; i < 20; i++)
                {
                    if ((i & 1) == 1) continue;
                    float a0 = i / 20f * (float)System.Math.PI * 2f;
                    float a1 = (i + 1.3f) / 20f * (float)System.Math.PI * 2f;
                    Line(ex + (float)System.Math.Cos(a0) * er, ey + (float)System.Math.Sin(a0) * er,
                        ex + (float)System.Math.Cos(a1) * er, ey + (float)System.Math.Sin(a1) * er, ring);
                }
                Fill(new Rect(ex - cell * 0.18f, ey - cell * 0.18f, cell * 0.36f, cell * 0.36f),
                    new Color(1f, 0.85f, 0.45f, 1f - t));
            }

            foreach (var beetle in _mining.Beetles)
            {
                float bx = originX + beetle.X * cell, by = originY + beetle.Y * cell;
                Color bug = beetle.Chasing
                    ? new Color(1f, 0.36f, 0.24f, 1f)
                    : new Color(0.84f, 0.52f, 0.34f, 1f);
                Fill(new Rect(bx - cell * 0.34f, by - cell * 0.30f, cell * 0.68f, cell * 0.60f), bug);
                float leg = (int)(beetle.Phase * 8f) % 2 == 0 ? 1f : -1f;
                Fill(new Rect(bx - cell * 0.55f, by - cell * 0.10f + leg * cell * 0.12f, cell * 0.22f, cell * 0.18f), bug);
                Fill(new Rect(bx + cell * 0.33f, by - cell * 0.10f - leg * cell * 0.12f, cell * 0.22f, cell * 0.18f), bug);
            }

            // 像素机器人：方块身体 + 朝向眼睛
            float size = Mathf.Max(12f, cell * 0.86f);
            Color body = _mining.HurtFlash > 0f ? new Color(1f, 0.5f, 0.5f, 1f) : new Color(0.35f, 0.78f, 0.96f, 1f);
            Fill(new Rect(px - size * 0.42f, py - size * 0.50f, size * 0.84f, size), body);
            Fill(new Rect(px - size * 0.28f, py - size * 0.72f, size * 0.56f, size * 0.24f), body);
            float eye = _mining.FacingX >= 0f ? size * 0.14f : -size * 0.24f;
            Fill(new Rect(px + eye, py - size * 0.28f, size * 0.12f, size * 0.12f), new Color(0.03f, 0.06f, 0.10f, 1f));

            // 常驻半透明朝向弧：不点击时也显示剑气范围与朝向。
            float attackArc = MiningMiniGame.AttackArcDegrees * (float)System.Math.PI / 180f;
            float swingRadius = MiningMiniGame.AttackRange * cell;
            float baseAngle = (float)System.Math.Atan2(_mining.FacingY, _mining.FacingX);
            Color idleArc = new Color(0.65f, 0.84f, 1f, 0.32f);
            for (int i = 0; i < 16; i++)
            {
                float t0 = i / 16f, t1 = (i + 1) / 16f;
                float a0 = baseAngle + (t0 - 0.5f) * attackArc;
                float a1 = baseAngle + (t1 - 0.5f) * attackArc;
                Line(px + (float)System.Math.Cos(a0) * swingRadius,
                    py + (float)System.Math.Sin(a0) * swingRadius,
                    px + (float)System.Math.Cos(a1) * swingRadius,
                    py + (float)System.Math.Sin(a1) * swingRadius, idleArc);
            }
            float halfArc = attackArc * 0.5f;
            Line(px, py, px + (float)System.Math.Cos(baseAngle - halfArc) * swingRadius,
                py + (float)System.Math.Sin(baseAngle - halfArc) * swingRadius, idleArc);
            Line(px, py, px + (float)System.Math.Cos(baseAngle + halfArc) * swingRadius,
                py + (float)System.Math.Sin(baseAngle + halfArc) * swingRadius, idleArc);

            // 点击后的高亮挥砍弧：以鼠标朝向为中心、张角 60° 的扇形
            if (_mining.IsSwinging && _mining.SwingProgress < 1f)
            {
                Color slash = new Color(1f, 0.92f, 0.55f, 1f - _mining.SwingProgress);
                for (int i = 0; i < 16; i++)
                {
                    float t0 = i / 16f, t1 = (i + 1) / 16f;
                    float a0 = baseAngle + (t0 - 0.5f) * attackArc;
                    float a1 = baseAngle + (t1 - 0.5f) * attackArc;
                    Line(px + (float)System.Math.Cos(a0) * swingRadius,
                        py + (float)System.Math.Sin(a0) * swingRadius,
                        px + (float)System.Math.Cos(a1) * swingRadius,
                        py + (float)System.Math.Sin(a1) * swingRadius, slash);
                }
            }

            Fill(new Rect(14f, 14f, 520f, 64f), new Color(0.03f, 0.05f, 0.08f, 0.82f));
            GUI.Label(new Rect(26f, 20f, 500f, 24f),
                "生命 " + _mining.Health + " / " + MiningMiniGame.MaxHealth +
                "   已挖 " + _mining.OreMined +
                "   击杀 " + _mining.BeetlesKilled +
                "   存活 " + _mining.ElapsedTime.ToString("0.0") + "s", _labelStyle);
            GUI.Label(new Rect(26f, 46f, 500f, 20f),
                "甲虫刷新间隔 " + _mining.CurrentSpawnInterval.ToString("0.00") + "s（随时间越来越快）", _smallStyle);
            GUI.Label(new Rect(18f, h - 34f, w - 36f, 22f),
                "WASD 移动 · 鼠标控制朝向 · 左键点击立即攻击（可高速连点） · 靠近洞壁表面矿石自动采集 1 秒", _smallStyle);
            if (!string.IsNullOrEmpty(_collectFeedback))
                GUI.Label(new Rect(0f, h - 66f, w, 24f), _collectFeedback, _centerStyle);
        }

        // ---- 左侧航线图 ----

        private void DrawMapPanel(StarMapSnapshot map, float w, float h)
        {
            float margin = 20f;
            float top = ContentTop;
            float leftW = Mathf.Max(460f, w * 0.555f);
            var panel = new Rect(margin, top, leftW, h - top - margin);
            Fill(panel, _panelColor);
            Fill(new Rect(panel.x, panel.y, 3f, panel.height), _accentColor);

            GUI.Label(new Rect(panel.x + 18f, panel.y + 12f, panel.width - 36f, 26f), "星区航线图", _sectionStyle);
            GUI.Label(new Rect(panel.x + 18f, panel.y + 38f, panel.width - 36f, 20f),
                (map.Nodes != null ? map.Nodes.Length : 0) + " 个已知星系 · 虚线为既有跳跃通道 · 右侧点选任务", _smallStyle);

            float footerH = 132f;
            var chart = new Rect(panel.x + 16f, panel.y + 66f, panel.width - 32f,
                panel.height - 66f - footerH - 12f);
            Fill(chart, _panelDarkColor);
            DrawGrid(chart);
            DrawRoutes(map, chart);
            DrawNodes(map, chart);
            DrawMissionMarkers(map, chart);

            GUI.Label(new Rect(chart.x + 12f, chart.y + chart.height - 24f, chart.width - 24f, 18f),
                "■ 当前所在    □ 未探明    ◆ 任务目标    ···· 跳跃通道", _smallStyle);

            DrawFleetBrief(panel, footerH);
        }

        private void DrawGrid(Rect chart)
        {
            for (int i = 1; i < 8; i++)
            {
                float x = chart.x + chart.width * i / 8f;
                Fill(new Rect(x, chart.y, 1f, chart.height), new Color(0.16f, 0.24f, 0.34f, 0.45f));
            }
            for (int i = 1; i < 6; i++)
            {
                float y = chart.y + chart.height * i / 6f;
                Fill(new Rect(chart.x, y, chart.width, 1f), new Color(0.16f, 0.24f, 0.34f, 0.45f));
            }
        }

        private void DrawRoutes(StarMapSnapshot map, Rect chart)
        {
            if (map.Nodes == null) return;
            for (int i = 0; i < map.Nodes.Length; i++)
            {
                var node = map.Nodes[i];
                if (node.Neighbors == null) continue;
                float x1 = NodeScreenX(node, chart), y1 = NodeScreenY(node, chart);
                foreach (var neighbor in node.Neighbors)
                {
                    int index = IndexOf(map, neighbor);
                    if (index <= i) continue; // 每条航线只画一次
                    var other = map.Nodes[index];
                    Line(x1, y1, NodeScreenX(other, chart), NodeScreenY(other, chart),
                        new Color(0.24f, 0.36f, 0.5f, 0.75f));
                }
            }
        }

        private void DrawNodes(StarMapSnapshot map, Rect chart)
        {
            if (map.Nodes == null) return;
            foreach (var node in map.Nodes)
            {
                float x = NodeScreenX(node, chart), y = NodeScreenY(node, chart);
                bool current = node.IsCurrent;
                bool visited = node.IsVisited || current;

                if (current)
                    Fill(new Rect(x - 15f, y - 15f, 30f, 30f), new Color(_accentColor.r, _accentColor.g, _accentColor.b, 0.28f));

                Color dot = current ? _accentColor
                    : visited ? new Color(0.78f, 0.85f, 0.94f)
                    : new Color(0.40f, 0.47f, 0.56f);
                float size = current ? 12f : 9f;
                Fill(new Rect(x - size * 0.5f, y - size * 0.5f, size, size), dot);
                if (!visited)
                    Fill(new Rect(x - 2f, y - 2f, 4f, 4f), _panelDarkColor);

                var nameStyle = current ? _nodeCurrentStyle : visited ? _nodeNameStyle : _nodeDimStyle;
                GUI.Label(new Rect(x + 13f, y - 16f, 180f, 18f),
                    node.Name + (current ? "（当前）" : ""), nameStyle);
                GUI.Label(new Rect(x + 13f, y + 1f, 180f, 16f),
                    (string.IsNullOrEmpty(node.Threat) ? "" : "威胁 " + node.Threat) +
                    (visited || current ? "" : " · 未探明"), _smallStyle);
            }
        }

        private void DrawMissionMarkers(StarMapSnapshot map, Rect chart)
        {
            if (map.Missions == null) return;
            foreach (var mission in map.Missions)
            {
                int index = IndexOf(map, mission.TargetSystemId);
                if (index < 0) continue;
                var node = map.Nodes[index];
                float x = NodeScreenX(node, chart) + mission.MarkerOffsetX * chart.width;
                float y = NodeScreenY(node, chart) - mission.MarkerOffsetY * chart.height;

                Color color = mission.Available ? _goodColor : new Color(0.72f, 0.56f, 0.34f);
                if (mission.Key == _selectedKey)
                {
                    Fill(new Rect(x - 10f, y - 10f, 20f, 20f), new Color(color.r, color.g, color.b, 0.35f));
                    Fill(new Rect(x - 6f, y - 6f, 12f, 12f), color);
                    Fill(new Rect(x - 2f, y - 2f, 4f, 4f), _panelDarkColor);
                }
                else
                {
                    Fill(new Rect(x - 4f, y - 4f, 8f, 8f), color);
                }
            }
        }

        private void DrawFleetBrief(Rect panel, float footerH)
        {
            var footer = new Rect(panel.x + 16f, panel.y + panel.height - footerH, panel.width - 32f, footerH - 14f);
            Fill(footer, _panelAltColor);
            var story = Controller.Story;
            string speaker = story != null && !string.IsNullOrEmpty(story.Speaker) ? story.Speaker : "星零";
            GUI.Label(new Rect(footer.x + 14f, footer.y + 8f, footer.width - 28f, 20f),
                "舰队简报 · " + speaker, _sectionStyle);
            GUI.Label(new Rect(footer.x + 14f, footer.y + 32f, footer.width - 28f, 66f),
                story != null ? story.Text : "等待剧情同步。", _bodyStyle);
        }

        // ---- 右侧任务清单与详情 ----

        private void DrawMissionPanel(StarMapSnapshot map, float w, float h)
        {
            float leftW = Mathf.Max(460f, w * 0.555f);
            float x = 20f + leftW + 20f;
            var panel = new Rect(x, ContentTop, w - x - 20f, h - ContentTop - 20f);
            Fill(panel, _panelColor);
            Fill(new Rect(panel.x, panel.y, 3f, panel.height), _accentColor);

            var selected = SelectedMission(map);
            int available = 0;
            if (map.Missions != null)
                foreach (var mission in map.Missions) if (mission.Available) available++;

            GUI.Label(new Rect(panel.x + 18f, panel.y + 12f, panel.width - 36f, 26f),
                "任务清单   " + available + " / " + (map.Missions != null ? map.Missions.Length : 0) + " 可接", _sectionStyle);

            float y = panel.y + 46f;
            if (map.Missions != null)
            {
                foreach (var mission in map.Missions)
                {
                    var card = new Rect(panel.x + 14f, y, panel.width - 28f, 52f);
                    bool selectedCard = mission.Key == _selectedKey;
                    var style = selectedCard ? _cardSelectedStyle : mission.Available ? _cardStyle : _cardLockedStyle;
                    string text = (selectedCard ? "▶ " : "   ") + mission.Title + "    [" + mission.Category +
                        " / 难度 " + mission.Difficulty + "]\n   " + MissionStatusLine(mission);
                    if (GUI.Button(card, text, style)) _selectedKey = mission.Key;
                    Fill(new Rect(card.x, card.y + 8f, 3f, card.height - 16f),
                        mission.Available ? _goodColor : new Color(0.6f, 0.48f, 0.34f));
                    y += 58f;
                }
            }

            float detailTop = y + 2f;
            var detail = new Rect(panel.x + 14f, detailTop, panel.width - 28f,
                panel.y + panel.height - detailTop - 14f);
            Fill(detail, _panelDarkColor);
            if (selected == null)
            {
                GUI.Label(new Rect(detail.x + 18f, detail.y + 18f, detail.width - 36f, 24f),
                    "没有可显示的任务。", _labelStyle);
                return;
            }
            // 点击卡片后同一帧就刷新详情，IMGUI 的下一帧再统一重画高亮。
            DrawMissionDetail(map, detail, SelectedMission(map));
        }

        private void DrawMissionDetail(StarMapSnapshot map, Rect detail, StarMapMissionView mission)
        {
            float x = detail.x + 18f;
            float w = detail.width - 36f;
            float y = detail.y + 12f;

            // 出发按钮固定在详情右上角：无论下方正文多长都不会和按钮互相挤压。
            float actionW = 168f;
            var action = new Rect(detail.x + detail.width - actionW - 16f, y, actionW, 34f);
            GUI.Label(new Rect(x, y, w - actionW - 12f, 26f), mission.Title, _detailTitleStyle);
            if (mission.Available)
            {
                if (GUI.Button(action, "开始任务 · 出发", _primaryStyle))
                    Controller.StartStarMapMission(mission.Key);
            }
            else
            {
                Fill(action, new Color(0.16f, 0.14f, 0.12f, 1f));
                GUI.Label(action, "任务锁定", _centerStyle);
            }
            y += 38f;

            GUI.Label(new Rect(x, y, w, 18f),
                mission.Category + " · 难度 " + mission.Difficulty + " · 目标 " + NodeName(map, mission.TargetSystemId),
                _smallStyle);
            y += 20f;

            if (!string.IsNullOrEmpty(Controller.StarMapMessage))
            {
                GUI.Label(new Rect(x, y, w, 18f), Controller.StarMapMessage, _warnStyle);
                y += 18f;
            }

            Fill(new Rect(x, y, w, 1f), _lineColor);
            y += 8f;

            GUI.Label(new Rect(x, y, w, 18f), "任务目标", _sectionStyle);
            y += 19f;
            GUI.Label(new Rect(x, y, w, 36f), mission.Objective ?? "-", _bodyStyle);
            y += 38f;

            bool compact = detail.height < 300f;
            bool veryCompact = detail.height < 230f;
            if (!compact)
            {
                GUI.Label(new Rect(x, y, w, 18f), "简报", _sectionStyle);
                y += 19f;
                GUI.Label(new Rect(x, y, w, 38f), mission.Summary ?? "-", _bodyStyle);
                y += 40f;
            }

            GUI.Label(new Rect(x, y, w, 18f), "条件与奖励", _sectionStyle);
            y += 19f;
            string requirement = RequirementLine(map, mission);
            if (!mission.Available && !string.IsNullOrEmpty(mission.LockHint))
                requirement = mission.LockHint + " · " + requirement;
            GUI.Label(new Rect(x, y, w, 34f), requirement, _bodyStyle);
            y += 34f;

            if (!veryCompact)
            {
                GUI.Label(new Rect(x, y, w, 18f), "奖励：" + (mission.RewardHint ?? "-"), _labelStyle);
                y += 18f;
                if (mission.CompletionCount > 0)
                    GUI.Label(new Rect(x, y, w, 16f), "该任务已执行 " + mission.CompletionCount + " 次", _smallStyle);
            }
        }

        private static string RequirementLine(StarMapSnapshot map, StarMapMissionView mission)
        {
            var parts = new System.Collections.Generic.List<string>();
            if (!string.IsNullOrEmpty(mission.RequiredCounterId))
            {
                string name = mission.RequiredCounterId == "battlesWon" ? "胜场"
                    : mission.RequiredCounterId == "battlesLost" ? "败场"
                    : mission.RequiredCounterId;
                parts.Add(name + " ≥ " + mission.RequiredCounterValue);
            }
            if (mission.RequiredMerit > 0) parts.Add("军功 ≥ " + mission.RequiredMerit);
            if (parts.Count == 0) return "无前置条件。接取后立即进入任务简报。";
            string suffix = mission.RequiredMerit > 0 ? "（当前军功 " + map.Merit + "）" : "";
            return string.Join(" · ", parts.ToArray()) + suffix;
        }

        private static string MissionStatusLine(StarMapMissionView mission)
        {
            if (!mission.Available)
                return "锁定 · " + (string.IsNullOrEmpty(mission.LockHint) ? "条件未满足" : mission.LockHint);
            if (mission.CompletionCount > 0) return "可再次接取 · 已执行 " + mission.CompletionCount + " 次";
            return !string.IsNullOrEmpty(mission.MissionId) ? "可接取 · 战斗任务" : "可接取 · 剧情任务";
        }

        private StarMapMissionView SelectedMission(StarMapSnapshot map)
        {
            if (map.Missions == null || map.Missions.Length == 0)
            {
                _selectedKey = null;
                return null;
            }
            foreach (var mission in map.Missions)
                if (mission.Key == _selectedKey) return mission;
            _selectedKey = map.Missions[0].Key;
            return map.Missions[0];
        }

        // ---- 绘制工具 ----

        private void EnsureBuilt()
        {
            if (_built) return;
            _built = true;

            _white = Solid(Color.white);
            _accentColor = new Color(0.34f, 0.78f, 0.96f, 1f);
            _lineColor = new Color(0.20f, 0.29f, 0.40f, 0.9f);
            _goodColor = new Color(0.38f, 0.85f, 0.56f, 1f);
            _warnColor = new Color(0.96f, 0.76f, 0.32f, 1f);
            _panelColor = new Color(0.055f, 0.075f, 0.12f, 1f);
            _panelAltColor = new Color(0.085f, 0.115f, 0.175f, 1f);
            _panelDarkColor = new Color(0.025f, 0.035f, 0.06f, 1f);
            _panelAlt = Solid(_panelAltColor);
            _accent = Solid(_accentColor);

            _background = BuildStarfield(256, 144);

            Color bright = new Color(0.93f, 0.96f, 1f, 1f);
            Color muted = new Color(0.58f, 0.67f, 0.78f, 1f);
            Color faint = new Color(0.45f, 0.53f, 0.63f, 1f);

            _titleStyle = Clone(GUI.skin.label, 21, bright, TextAnchor.UpperLeft, false);
            _subtitleStyle = Clone(GUI.skin.label, 11, muted, TextAnchor.UpperLeft, false);
            _sectionStyle = Clone(GUI.skin.label, 13, new Color(0.70f, 0.84f, 0.96f, 1f), TextAnchor.UpperLeft, false);
            _labelStyle = Clone(GUI.skin.label, 12, bright, TextAnchor.UpperLeft, false);
            _smallStyle = Clone(GUI.skin.label, 10, faint, TextAnchor.UpperLeft, false);
            _bodyStyle = Clone(GUI.skin.label, 12, new Color(0.82f, 0.87f, 0.94f, 1f), TextAnchor.UpperLeft, true);
            _rightStyle = Clone(GUI.skin.label, 13, bright, TextAnchor.MiddleRight, false);
            _rightSmallStyle = Clone(GUI.skin.label, 10, muted, TextAnchor.MiddleRight, false);
            _centerStyle = Clone(GUI.skin.label, 12, muted, TextAnchor.MiddleCenter, false);
            _warnStyle = Clone(GUI.skin.label, 11, _warnColor, TextAnchor.MiddleLeft, false);
            _detailTitleStyle = Clone(GUI.skin.label, 18, bright, TextAnchor.UpperLeft, false);

            _nodeNameStyle = Clone(GUI.skin.label, 11, bright, TextAnchor.UpperLeft, false);
            _nodeCurrentStyle = Clone(GUI.skin.label, 11, _accentColor, TextAnchor.UpperLeft, false);
            _nodeDimStyle = Clone(GUI.skin.label, 11, faint, TextAnchor.UpperLeft, false);

            _cardStyle = Clone(GUI.skin.button, 12, bright, TextAnchor.MiddleLeft, false);
            _cardStyle.normal.background = _panelAlt;
            _cardStyle.hover.background = Solid(new Color(0.12f, 0.17f, 0.25f, 1f));
            _cardStyle.active.background = _accent;
            _cardStyle.active.textColor = new Color(0.03f, 0.08f, 0.12f, 1f);

            _cardSelectedStyle = Clone(GUI.skin.button, 12, bright, TextAnchor.MiddleLeft, false);
            _cardSelectedStyle.normal.background = Solid(new Color(0.10f, 0.22f, 0.31f, 1f));
            _cardSelectedStyle.hover.background = Solid(new Color(0.13f, 0.28f, 0.39f, 1f));
            _cardSelectedStyle.active.background = _accent;

            _cardLockedStyle = Clone(GUI.skin.button, 12, faint, TextAnchor.MiddleLeft, false);
            _cardLockedStyle.normal.background = Solid(new Color(0.07f, 0.085f, 0.11f, 1f));
            _cardLockedStyle.hover.background = Solid(new Color(0.09f, 0.11f, 0.14f, 1f));

            _primaryStyle = Clone(GUI.skin.button, 14, new Color(0.88f, 1f, 0.92f, 1f), TextAnchor.MiddleCenter, false);
            _primaryStyle.normal.background = Solid(new Color(0.10f, 0.32f, 0.21f, 1f));
            _primaryStyle.hover.background = Solid(new Color(0.14f, 0.45f, 0.28f, 1f));
            _primaryStyle.active.background = Solid(_goodColor);
            _primaryStyle.active.textColor = new Color(0.02f, 0.10f, 0.05f, 1f);
        }

        private static GUIStyle Clone(GUIStyle source, int fontSize, Color textColor,
            TextAnchor anchor, bool wrap)
        {
            var style = new GUIStyle(source)
            {
                fontSize = fontSize,
                alignment = anchor,
                wordWrap = wrap
            };
            style.normal.textColor = textColor;
            style.hover.textColor = textColor;
            style.active.textColor = textColor;
            return style;
        }

        private static Texture2D Solid(Color color)
        {
            var texture = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            texture.SetPixel(0, 0, color);
            texture.Apply();
            return texture;
        }

        private void Fill(Rect rect, Color color)
        {
            GUI.color = color;
            GUI.DrawTexture(rect, _white);
            GUI.color = Color.white;
        }

        private void Line(float x1, float y1, float x2, float y2, Color color)
        {
            float dx = x2 - x1, dy = y2 - y1;
            float length = Mathf.Sqrt(dx * dx + dy * dy);
            int steps = (int)Mathf.Max(1f, length / 4f);
            GUI.color = color;
            for (int i = 0; i <= steps; i++)
            {
                float t = i / (float)steps;
                GUI.DrawTexture(new Rect(x1 + dx * t, y1 + dy * t, 2f, 2f), _white);
            }
            GUI.color = Color.white;
        }

        private static float NodeScreenX(StarMapNodeView node, Rect chart)
            => chart.x + 30f + node.X * (chart.width - 60f);

        private static float NodeScreenY(StarMapNodeView node, Rect chart)
            => chart.y + 26f + (1f - node.Y) * (chart.height - 58f);

        private static int IndexOf(StarMapSnapshot map, string systemId)
        {
            if (map.Nodes == null || string.IsNullOrEmpty(systemId)) return -1;
            for (int i = 0; i < map.Nodes.Length; i++)
                if (map.Nodes[i].SystemId == systemId) return i;
            return -1;
        }

        private static string NodeName(StarMapSnapshot map, string systemId)
        {
            int index = IndexOf(map, systemId);
            return index >= 0 ? map.Nodes[index].Name : systemId;
        }

        private static Texture2D BuildStarfield(int width, int height)
        {
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false);
            for (int y = 0; y < height; y++)
            {
                float t = y / (float)(height - 1);
                Color baseColor = Color.Lerp(new Color(0.012f, 0.016f, 0.032f),
                    new Color(0.035f, 0.028f, 0.075f), t);
                for (int x = 0; x < width; x++)
                {
                    float glow = Nebula(x, y, width, height);
                    Color color = new Color(
                        Mathf.Clamp01(baseColor.r + glow * 0.05f),
                        Mathf.Clamp01(baseColor.g + glow * 0.035f),
                        Mathf.Clamp01(baseColor.b + glow * 0.095f), 1f);
                    float noise = Hash(x, y);
                    if (noise > 0.9962f)
                    {
                        float b = Mathf.Clamp01(0.55f + (noise - 0.9962f) * 60f);
                        color = new Color(b, b, Mathf.Clamp01(b * 0.96f), 1f);
                    }
                    else if (noise > 0.988f)
                    {
                        float b = 0.14f + (noise - 0.988f) * 7f;
                        color = new Color(b, b, Mathf.Clamp01(b * 1.25f), 1f);
                    }
                    texture.SetPixel(x, y, color);
                }
            }
            texture.Apply();
            return texture;
        }

        private static float Nebula(int x, int y, int width, int height)
        {
            float nx = x / (float)width, ny = y / (float)height;
            float a = 1f - Distance(nx, ny, 0.72f, 0.30f) * 2.1f;
            float b = 1f - Distance(nx, ny, 0.28f, 0.74f) * 2.6f;
            return Mathf.Clamp01(a) * 0.62f + Mathf.Clamp01(b) * 0.38f;
        }

        private static float Distance(float x1, float y1, float x2, float y2)
        {
            float dx = x1 - x2, dy = y1 - y2;
            return Mathf.Sqrt(dx * dx + dy * dy);
        }

        private static float Hash(int x, int y)
        {
            unchecked
            {
                int h = x * 374761393 + y * 668265263;
                h = (h ^ (h >> 13)) * 1274126177;
                h ^= h >> 16;
                return (h & 0x7fffffff) / (float)int.MaxValue;
            }
        }
    }
}
