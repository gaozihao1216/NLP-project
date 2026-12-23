// 星图指挥界面：顶部资源栏 + 左侧航线图 + 右侧任务清单与详情。
//
// 全部用 IMGUI 绘制，不依赖场景资产；打开时由 BattleSceneController 停用相机、
// 隐藏战斗视图并抑制 HUD，所以背景不会透出战场。
//
// 数据只读 StarMapSnapshot：任务是否可用已经由门面按剧情 hub 节点条件算好，
// 这里只负责显示与把点击转成 StartStarMapMission。

using UnityEngine;
using System.Collections.Generic;
using StarPawn.Fleet.Contracts;
using StarPawn.Foundation;
using StarPawn.Navigation.Contracts;

namespace StarPawn.Presentation
{
    public class StarMapDemoView : MonoBehaviour
    {
        private enum MainTab { StarMap, WeaponLibrary, SkillTree, Repair, Collection, Shop }

        public BattleSceneController Controller;

        private MainTab _tab = MainTab.StarMap;
        private StarPawn.Foundation.EntityId _selectedShip;
        private Vector2 _equipmentScroll;
        private Vector2 _equipmentUpgradeScroll;
        private Vector2 _shopScroll;
        private string _equipmentCategory = "全部";
        private string _selectedSkillNodeId;
        private StarPawn.Foundation.EntityId _selectedRepairShip;
        private Vector2 _repairScroll;
        private MiningMiniGame _mining;
        private float _lastMiningTime;
        private int _miningSeed = 20261218;
        private string _collectFeedback;
        private bool _miningAttackQueued;

        private bool _missionsCollapsed, _infoExpanded;
        private Vector2 _missionScroll, _briefScroll;
        private string _briefKey;
        private GUIStyle _mapCaption, _mapHeading, _mapText, _mapButton, _mapLaunch;
        private static readonly Color Glass = new Color(0.026f, 0.058f, 0.105f, 0.93f);
        private static readonly Color Ice = new Color(0.39f, 0.85f, 1f);
        private static readonly Color Gold = new Color(1f, 0.75f, 0.33f);
        private string _selectedKey;
        private string _hoverMissionKey;
        private string _hoverNodeId;
        private const float MaxMapZoom = 10f;
        private const float DetailThreshold = 0.50f;
        private const float DetailFadeRange = 0.15f;
        private float _mapZoom = 1f;
        private float _mapFocusX;
        private float _mapFocusZ;
        private bool _mapFocusValid;
        private string _mapFocusMapId;
        private bool _starMapWasOpen;
        private bool _mapDragging;
        private bool _mapDragMoved;
        private Vector2 _mapDragStart;
        private float _mapDragFocusX;
        private float _mapDragFocusZ;
        private float _mapDragScale;
        private string _mapPressMissionKey;
        private string _mapPressNodeId;
        private Texture2D _white;
        private Texture2D _background;
        private Texture2D _glowTexture;
        private Texture2D _ringTexture;
        private Texture2D _diamondTexture;
        private Texture2D _galaxyTexture;
        private int _nebulaSeed;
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
        private GUIStyle _nodeCurrentStyle;
        private GUIStyle _nodeDimStyle;
        private GUIStyle _nodeNameCenterStyle;
        private GUIStyle _nodeCurrentCenterStyle;
        private GUIStyle _nodeDimCenterStyle;
        private GUIStyle _smallCenterStyle;
        private GUIStyle _tableLabelStyle;
        private GUIStyle _tableValueStyle;
        private GUIStyle _tableTintStyle;
        private GUIStyle _tooltipBodyStyle;
        private GUIStyle _healthStyle;
        private GUIStyle _cardStyle;
        private GUIStyle _cardSelectedStyle;
        private GUIStyle _cardLockedStyle;
        private GUIStyle _primaryStyle;
        private GUIStyle _warnStyle;
        private GUIStyle _detailTitleStyle;
        private GUIStyle _chipStyle;
        private GUIStyle _chipSelectedStyle;
        private GUIStyle _cardTitleStyle;
        private GUIStyle _goodStyle;
        private GUIStyle _badgeStyle;

        private void Update()
        {
            bool starMapOpen = Controller != null && Controller.StarMapVisible;
            if (starMapOpen && !_starMapWasOpen)
            {
                _mapZoom = 1f;
                _mapFocusValid = false;
                _mapFocusMapId = null;
                _mapDragging = false;
                _mapDragMoved = false;
            }
            _starMapWasOpen = starMapOpen;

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
            if (_tab != MainTab.StarMap)
                GUI.DrawTexture(new Rect(0f, 0f, w, h), _background);
            if (map == null)
            {
                Fill(new Rect(0f, 0f, w, h), _panelDarkColor);
                GUI.Label(new Rect(24f, 24f, w - 48f, 30f), "星图数据未装配（GameServices.StarMaps 为空）", _titleStyle);
                return;
            }

            if (_tab == MainTab.StarMap)
            {
                DrawMapPanel(map, w, h);
                DrawMissionPanel(map, w, h);
                DrawChartHeader(map, w);
                return;
            }

            DrawTopBar(map, w);
            DrawTabs(w);
            switch (_tab)
            {
                case MainTab.WeaponLibrary:
                    DrawEquipmentPage(w, h);
                    break;
                case MainTab.SkillTree:
                    DrawSkillTreePage(w, h);
                    break;
                case MainTab.Repair:
                    DrawRepairPage(w, h);
                    break;
                case MainTab.Collection:
                    DrawCollectionPage(w, h);
                    break;
                case MainTab.Shop:
                    DrawShopPage(w, h);
                    break;
            }
        }

        // ---- 顶部资源栏 ----

        private void DrawTopBar(StarMapSnapshot map, float w)
        {
            Fill(new Rect(0f, 0f, w, 64f), Glass);
            Fill(new Rect(0f, 63f, w, 1f), _lineColor);
            float slot = Mathf.Min(110f, w * 0.116f);
            float start = w - slot * 5f;
            bool wide = w >= 880f;
            if (wide)
            {
                var center = new Vector2(38f, 32f);
                DrawGlow(center, 86f, new Color(0.15f, 0.65f, 1f, 0.38f));
                DrawRing(center, 40f, Ice);
                DrawDiamond(center, 14f, Ice);
                DrawDiamond(center + new Vector2(14f, -14f), 7f, Gold);
            }
            float left = wide ? 74f : 12f;
            GUI.Label(new Rect(left, 7f, start - left - 6f, 28f), map.Title ?? "星图", _mapHeading);
            GUI.Label(new Rect(left, 35f, start - left - 6f, 22f),
                (map.Subtitle ?? "") + "   ·   当前星系  " + NodeName(map, map.CurrentSystemId.ToString()), _mapCaption);

            void Stat(int i, string title, int value)
            {
                float x = start + i * slot;
                Fill(new Rect(x, 15f, 1f, 34f), _lineColor);
                GUI.Label(new Rect(x + 10f, 9f, slot - 10f, 18f), title, _mapCaption);
                GUI.Label(new Rect(x + 10f, 27f, slot - 10f, 28f), value.ToString(), _mapHeading);
            }
            Stat(0, "信用点", map.Credits);
            Stat(1, "合金", map.Alloy);
            Stat(2, "技能点", map.SkillPoints);
            Stat(3, "军功", map.Merit);
            Stat(4, "在编舰", map.FleetShips);
        }

        // ---- 主界面页签切换 ----

        private void DrawTabs(float w)
        {
            float x = 16f, y = 72f, bh = 32f;
            float step = Mathf.Min(124f, (w - 156f) / 6f);
            for (int i = 0; i < ChartTabs.Length + 1; i++)
            {
                var tab = new Rect(x + i * step, y, step - 4f, bh);
                string label = i < ChartTabs.Length ? ChartTabs[i] : "舰队商店";
                if (GUI.Button(tab, label, _mapButton)) _tab = (MainTab)i;
                if ((int)_tab == i) Fill(new Rect(tab.x, tab.yMax - 2f, tab.width, 2f), Ice);
            }
            float hintX = x + (ChartTabs.Length + 1) * step + 8f;
            GUI.Label(new Rect(hintX, y + 5f, Mathf.Max(0f, w - hintX - 20f), 22f),
                "舰队指挥中心", _mapCaption);
        }

        // ---- 战舰升级页（武器库风格）----

        /// <summary>
        /// 战舰整备页（新版）：左侧主舰列表 + 护航仓储概览，右侧主舰详情与分类卡片网格。
        /// 护航舰强化统一走技能树「护航」分支，这里不再平铺 20 艘同型舰。
        /// </summary>
        private void DrawEquipmentPage(float w, float h)
        {
            var view = Controller.Equipment;
            float leftW = Mathf.Clamp(w * 0.27f, 320f, 400f);
            var left = new Rect(20f, ContentTop, leftW, h - ContentTop - 20f);
            Fill(left, _panelColor);
            Fill(new Rect(left.x, left.y, 3f, left.height), _accentColor);
            GUI.Label(new Rect(left.x + 18f, left.y + 12f, left.width - 36f, 28f), "战舰整备", _detailTitleStyle);
            GUI.Label(new Rect(left.x + 18f, left.y + 42f, left.width - 36f, 18f), "单舰改装 · 仅主舰", _smallStyle);

            if (view == null || view.Ships == null || view.Ships.Length == 0)
            {
                GUI.Label(new Rect(left.x + 18f, left.y + 76f, left.width - 36f, 40f),
                    "武器库中没有可升级的主舰。", _bodyStyle);
                return;
            }
            if (!HasShip(view, _selectedShip)) _selectedShip = view.Ships[0].ShipId;

            // 护航仓储：容量、占用与前往技能树的入口。
            var storageCard = new Rect(left.x + 12f, left.y + 66f, left.width - 24f, 92f);
            Fill(storageCard, _panelAltColor);
            Fill(new Rect(storageCard.x, storageCard.y, 3f, storageCard.height), _goodColor);
            GUI.Label(new Rect(storageCard.x + 12f, storageCard.y + 8f, storageCard.width - 24f, 18f),
                "护航仓储   " + view.EscortStorageUsed + " / " + view.EscortStorageCapacity, _labelStyle);
            var storageBar = new Rect(storageCard.x + 12f, storageCard.y + 30f, storageCard.width - 24f, 4f);
            Fill(storageBar, new Color(0.03f, 0.045f, 0.075f, 1f));
            float storagePct = view.EscortStorageCapacity > 0
                ? Mathf.Clamp01(view.EscortStorageUsed / (float)view.EscortStorageCapacity) : 0f;
            if (storagePct > 0f)
                Fill(new Rect(storageBar.x, storageBar.y, storageBar.width * storagePct, storageBar.height),
                    storagePct >= 1f ? _warnColor : _accentColor);
            GUI.Label(new Rect(storageCard.x + 12f, storageCard.y + 40f, storageCard.width - 24f, 18f),
                "护航舰强化见技能树「护航」分支", _smallStyle);
            if (GUI.Button(new Rect(storageCard.x + 12f, storageCard.y + 62f, 124f, 22f),
                    "前往技能升级 →", _chipSelectedStyle))
                _tab = MainTab.SkillTree;

            // 左侧主舰列表（只列主舰，数量少、无需折叠分组）。
            float listTop = storageCard.y + 104f;
            GUI.Label(new Rect(left.x + 18f, listTop - 22f, left.width - 36f, 18f),
                "主舰   ·   " + view.Ships.Length + " 艘", _smallStyle);
            var list = new Rect(left.x + 12f, listTop, left.width - 24f,
                Mathf.Max(60f, left.y + left.height - listTop - 10f));
            float rowW = list.width - 18f;
            float listContentH = Mathf.Max(list.height, view.Ships.Length * 92f + 6f);
            _equipmentScroll = GUI.BeginScrollView(list, _equipmentScroll, new Rect(0f, 0f, rowW, listContentH));
            float rowY = 0f;
            foreach (var ship in view.Ships)
            {
                if (ship == null) continue;
                var row = new Rect(0f, rowY, rowW, 84f);
                bool selected = _selectedShip.Equals(ship.ShipId);
                bool locked = ship.IsDestroyed || !ship.IsInFleet;
                var style = selected ? _cardSelectedStyle : locked ? _cardLockedStyle : _cardStyle;
                if (GUI.Button(row, "", style)) _selectedShip = ship.ShipId;
                if (selected) Fill(new Rect(row.x, row.y, 3f, row.height), _accentColor);

                Color tint = locked ? new Color(0.48f, 0.52f, 0.58f, 0.85f) : Color.white;
                var shipIcon = Controller.Icons.Ship(new ContentId(ship.DefinitionId),
                    ship.AssignedRole == SquadRole.Flagship, BattleIconStyle.Solid);
                DrawIcon(new Rect(row.x + 10f, row.y + 16f, 46f, 46f), shipIcon, tint);

                int leveled, total, currentLevels, maxLevels;
                EquipmentTotals(ship, out leveled, out total, out currentLevels, out maxLevels);
                string shipLabel = EquipmentShipName(ship);
                GUI.Label(new Rect(row.x + 64f, row.y + 6f, row.width - 78f, 22f),
                    shipLabel, _cardTitleStyle);
                GUI.Label(new Rect(row.x + 64f, row.y + 28f, row.width - 78f, 20f),
                    (string.IsNullOrEmpty(ship.ShipClass) ? "" : ship.ShipClass + " · ") +
                    RepairRoleText(ship.AssignedRole) + " · " + SquadLabel(ship.SquadIndex), _smallStyle);
                const float healthW = 84f;
                if (ShipHasHullStatus(ship))
                {
                    GUI.color = ShipHullColor(ship);
                    GUI.Label(new Rect(row.x + 64f, row.y + 48f, healthW, 18f),
                        ShipHullText(ship), _healthStyle);
                    GUI.color = Color.white;
                    GUI.Label(new Rect(row.x + 64f + healthW, row.y + 48f, row.width - 78f - healthW, 18f),
                        "· 已强化 " + leveled + "/" + total + " 项 · Lv " + currentLevels + "/" + maxLevels,
                        _smallStyle);
                }
                else
                {
                    GUI.Label(new Rect(row.x + 64f, row.y + 48f, row.width - 78f, 18f),
                        ShipUpgradeStatusText(ship) + " · 已强化 " + leveled + "/" + total +
                        " 项 · Lv " + currentLevels + "/" + maxLevels, _smallStyle);
                }
                var barBg = new Rect(row.x + 64f, row.y + 70f, row.width - 78f, 4f);
                Fill(barBg, new Color(0.03f, 0.045f, 0.075f, 1f));
                float progress = maxLevels > 0 ? Mathf.Clamp01(currentLevels / (float)maxLevels) : 0f;
                if (progress > 0f && !locked)
                    Fill(new Rect(barBg.x, barBg.y, barBg.width * progress, barBg.height),
                        selected ? _accentColor : new Color(0.30f, 0.62f, 0.78f, 0.85f));
                rowY += 92f;
            }
            GUI.EndScrollView();

            // 右侧主面板：主舰头部 + 分类筛选 + 卡片网格。
            var right = new Rect(left.x + leftW + 18f, ContentTop,
                w - left.x - leftW - 38f, h - ContentTop - 20f);
            Fill(right, _panelColor);
            Fill(new Rect(right.x, right.y, 3f, right.height), _accentColor);
            var selectedShip = FindShip(view, _selectedShip);
            if (selectedShip == null) return;

            Color headerTint = selectedShip.IsDestroyed || !selectedShip.IsInFleet
                ? new Color(0.48f, 0.52f, 0.58f, 0.85f) : Color.white;
            var headerIcon = Controller.Icons.Ship(new ContentId(selectedShip.DefinitionId),
                selectedShip.AssignedRole == SquadRole.Flagship, BattleIconStyle.Solid);
            DrawIcon(new Rect(right.x + 22f, right.y + 16f, 56f, 56f), headerIcon, headerTint);

            int upgraded, upgradeCount, levelSum, maxLevelSum;
            EquipmentTotals(selectedShip, out upgraded, out upgradeCount, out levelSum, out maxLevelSum);
            float summaryW = Mathf.Clamp(right.width * 0.28f, 150f, 220f);
            float titleW = Mathf.Max(120f, right.width - summaryW - 130f);
            GUI.Label(new Rect(right.x + 92f, right.y + 12f, titleW, 28f),
                EquipmentShipName(selectedShip), _detailTitleStyle);
            string headerInfo = (string.IsNullOrEmpty(selectedShip.ShipClass)
                    ? selectedShip.DefinitionId : selectedShip.ShipClass) +
                " · " + RepairRoleText(selectedShip.AssignedRole) + " · " + SquadLabel(selectedShip.SquadIndex);
            if (ShipHasHullStatus(selectedShip))
            {
                const float healthW = 90f;
                float baseW = Mathf.Max(60f, titleW - healthW - 8f);
                GUI.Label(new Rect(right.x + 92f, right.y + 42f, baseW, 18f), headerInfo, _smallStyle);
                GUI.color = ShipHullColor(selectedShip);
                GUI.Label(new Rect(right.x + 92f + baseW + 8f, right.y + 42f, healthW, 18f),
                    ShipHullText(selectedShip), _healthStyle);
                GUI.color = Color.white;
            }
            else
            {
                GUI.Label(new Rect(right.x + 92f, right.y + 42f, titleW, 18f),
                    headerInfo + " · " + ShipUpgradeStatusText(selectedShip), _smallStyle);
            }

            float summaryX = right.x + right.width - summaryW - 20f;
            GUI.Label(new Rect(summaryX, right.y + 14f, summaryW, 22f),
                "强化总等级   " + levelSum + " / " + maxLevelSum, _rightStyle);
            var headerBar = new Rect(summaryX, right.y + 44f, summaryW, 6f);
            Fill(headerBar, new Color(0.03f, 0.045f, 0.075f, 1f));
            float headerPct = maxLevelSum > 0 ? Mathf.Clamp01(levelSum / (float)maxLevelSum) : 0f;
            if (headerPct > 0f)
                Fill(new Rect(headerBar.x, headerBar.y, headerBar.width * headerPct, headerBar.height), _accentColor);
            GUI.Label(new Rect(summaryX, right.y + 55f, summaryW, 16f),
                "已强化 " + upgraded + " / " + upgradeCount + " 项", _rightSmallStyle);
            Fill(new Rect(right.x + 18f, right.y + 82f, right.width - 36f, 1f),
                new Color(0.16f, 0.25f, 0.36f, 0.8f));

            float y = right.y + 90f;
            if (!string.IsNullOrEmpty(Controller.UpgradeMessage))
            {
                var banner = new Rect(right.x + 18f, y, right.width - 36f, 26f);
                Fill(banner, new Color(0.12f, 0.16f, 0.20f, 1f));
                Fill(new Rect(banner.x, banner.y, 3f, banner.height), _warnColor);
                GUI.Label(new Rect(banner.x + 10f, banner.y + 4f, banner.width - 20f, 18f),
                    Controller.UpgradeMessage, _warnStyle);
                y += 34f;
            }
            GUI.Label(new Rect(right.x + 18f, y, right.width - 36f, 18f),
                "逐舰独立改装，消耗合金与信用点；护航舰强化已并入技能树", _smallStyle);
            y += 24f;

            if (selectedShip.Upgrades == null || selectedShip.Upgrades.Length == 0)
            {
                GUI.Label(new Rect(right.x + 18f, y + 20f, right.width - 36f, 24f),
                    "该舰没有可升级的改装项。", _bodyStyle);
                return;
            }

            // 分类筛选：全部 / 火力 / 防护 / 机动 / 指挥（以配置里的 category 为准）。
            var categories = new List<string> { "全部" };
            foreach (var row in selectedShip.Upgrades)
            {
                if (row == null) continue;
                string category = string.IsNullOrEmpty(row.Category) ? "其他" : row.Category;
                if (!categories.Contains(category)) categories.Add(category);
            }
            if (!categories.Contains(_equipmentCategory)) _equipmentCategory = "全部";
            float chipX = right.x + 18f;
            foreach (var category in categories)
            {
                var chip = new Rect(chipX, y, 70f, 26f);
                if (GUI.Button(chip, category,
                        _equipmentCategory == category ? _chipSelectedStyle : _chipStyle))
                    _equipmentCategory = category;
                chipX += 78f;
            }
            y += 36f;

            var visible = new List<UpgradeLevelView>();
            foreach (var row in selectedShip.Upgrades)
            {
                if (row == null) continue;
                string category = string.IsNullOrEmpty(row.Category) ? "其他" : row.Category;
                if (_equipmentCategory == "全部" || _equipmentCategory == category) visible.Add(row);
            }

            var cardsArea = new Rect(right.x + 14f, y, right.width - 28f,
                Mathf.Max(80f, right.y + right.height - y - 12f));
            if (visible.Count == 0)
            {
                GUI.Label(new Rect(cardsArea.x + 8f, cardsArea.y + 10f, cardsArea.width - 16f, 24f),
                    "该分类下没有改装项。", _bodyStyle);
                return;
            }
            float listW = cardsArea.width - 18f;
            bool twoCols = listW >= 720f;
            int cols = twoCols ? 2 : 1;
            const float cardGap = 12f;
            const float cardH = 104f;
            float cardW = (listW - cardGap * (cols - 1)) / cols;
            int gridRows = (visible.Count + cols - 1) / cols;
            float cardsContentH = Mathf.Max(cardsArea.height, gridRows * (cardH + cardGap) + cardGap);
            _equipmentUpgradeScroll = GUI.BeginScrollView(cardsArea, _equipmentUpgradeScroll,
                new Rect(0f, 0f, listW, cardsContentH));
            for (int i = 0; i < visible.Count; i++)
            {
                int col = i % cols;
                int gridRow = i / cols;
                var card = new Rect(col * (cardW + cardGap), gridRow * (cardH + cardGap), cardW, cardH);
                DrawUpgradeCard(card, visible[i], selectedShip, view);
            }
            GUI.EndScrollView();
        }

        /// <summary>升级卡片：左色条区分类别，显示等级点、当前/下一级效果、成本与升级按钮。</summary>
        private void DrawUpgradeCard(Rect card, UpgradeLevelView row, ShipUpgradeView ship,
            EquipmentUpgradeView view)
        {
            if (row == null || ship == null) return;
            Color categoryColor = UpgradeCategoryColor(row.Category);
            Fill(card, _panelAltColor);
            Fill(new Rect(card.x, card.y, 3f, card.height), categoryColor);

            string effectKey = string.IsNullOrEmpty(row.Effect) ? row.DimensionId : row.Effect;
            bool usableShip = !ship.IsDestroyed && ship.IsInFleet;
            bool affordable = row.NextCost != null && view != null &&
                view.Credits >= row.NextCost.Credits && view.Alloy >= row.NextCost.Alloy;
            bool can = row.CanUpgrade && usableShip && affordable;
            var icon = Controller.Icons.Resolve(row.IconId, UpgradeFallbackIcon(effectKey), BattleIconStyle.Solid);
            DrawIcon(new Rect(card.x + 14f, card.y + 16f, 42f, 42f), icon,
                can || row.Level > 0 ? Color.white : new Color(0.5f, 0.54f, 0.6f, 0.85f));

            GUI.Label(new Rect(card.x + 64f, card.y + 8f, Mathf.Max(60f, card.width - 160f), 20f),
                row.Name ?? row.DimensionId, _cardTitleStyle);
            GUI.Label(new Rect(card.x + card.width - 96f, card.y + 10f, 82f, 16f),
                "Lv " + row.Level + " / " + row.MaxLevel, _rightSmallStyle);
            for (int i = 0; i < row.MaxLevel; i++)
            {
                var pip = new Rect(card.x + card.width - 92f + i * 10f, card.y + 29f, 7f, 7f);
                Fill(pip, i < row.Level ? categoryColor : new Color(0.16f, 0.21f, 0.29f, 1f));
            }
            GUI.Label(new Rect(card.x + 64f, card.y + 27f, Mathf.Max(60f, card.width - 80f), 16f),
                row.Description ?? string.Empty, _smallStyle);

            string current = row.Level > 0
                ? "当前 " + UpgradeEffectLabel(row, row.Level * row.PercentPerLevel) : "当前 未强化";
            string next = row.Level < row.MaxLevel
                ? "下一级 " + UpgradeEffectLabel(row, row.PercentPerLevel) : "已满级";
            GUI.Label(new Rect(card.x + 64f, card.y + 43f, Mathf.Max(60f, card.width - 78f), 20f),
                current + "   →   " + next, _labelStyle);

            string costText = row.NextCost != null
                ? "合金 " + row.NextCost.Alloy + "  ·  信用点 " + row.NextCost.Credits
                : "已达最高等级";
            var costStyle = row.NextCost == null || affordable ? _smallStyle : _warnStyle;
            GUI.Label(new Rect(card.x + 64f, card.y + 66f, Mathf.Max(60f, card.width - 160f), 18f),
                costText, costStyle);

            var button = new Rect(card.x + card.width - 100f, card.y + 64f, 86f, 30f);
            if (can)
            {
                if (GUI.Button(button, "升级", _primaryStyle))
                    Controller.UpgradeEquipment(ship.ShipId, row.DimensionId);
            }
            else
            {
                Fill(button, new Color(0.11f, 0.13f, 0.17f, 1f));
                string reason = !usableShip
                    ? (ship.IsDestroyed ? "已击毁" : "不在舰队")
                    : row.Level >= row.MaxLevel ? "已满级"
                    : !string.IsNullOrEmpty(row.Reason) ? row.Reason
                    : !affordable ? "资源不足" : "不可升级";
                GUI.Label(button, reason, _smallCenterStyle);
            }
        }

        private Color UpgradeCategoryColor(string category)
        {
            switch (category)
            {
                case "火力": return new Color(1f, 0.55f, 0.30f, 1f);
                case "防护": return new Color(0.36f, 0.86f, 0.62f, 1f);
                case "机动": return new Color(0.52f, 0.62f, 1f, 1f);
                case "指挥": return new Color(0.74f, 0.55f, 1f, 1f);
                default: return _accentColor;
            }
        }

        private static bool ShipHasHullStatus(ShipUpgradeView ship)
            => ship != null && !ship.IsDestroyed && ship.IsInFleet;

        private static string ShipHullText(ShipUpgradeView ship)
            => "生命值 " + Mathf.RoundToInt(Mathf.Clamp01(ship.HullIntegrity01) * 100f) + "%";

        private Color ShipHullColor(ShipUpgradeView ship)
        {
            float integrity = ship != null ? Mathf.Clamp01(ship.HullIntegrity01) : 0f;
            if (ship == null || ship.IsDestroyed || integrity < 0.55f)
                return new Color(1f, 0.42f, 0.36f, 1f);
            if (integrity < 0.85f) return _warnColor;
            return _goodColor;
        }

        private static string ShipUpgradeStatusText(ShipUpgradeView ship)
        {
            if (ship == null) return "未知";
            if (ship.IsDestroyed) return "已击毁（保留，不可出击/升级/维修）";
            if (!ship.IsInFleet) return "不在编";
            return ShipHullText(ship);
        }

        private static string UpgradeEffectLabel(UpgradeLevelView row)
        {
            if (row == null) return "";
            string effect = string.IsNullOrEmpty(row.Effect) ? row.DimensionId : row.Effect;
            return UpgradeEffectLabel(row, row.PercentPerLevel);
        }

        private static string UpgradeEffectLabel(UpgradeLevelView row, float amount)
        {
            if (row == null) return "";
            string effect = string.IsNullOrEmpty(row.Effect) ? row.DimensionId : row.Effect;
            switch (effect)
            {
                case "accuracy":
                case "armor":
                case "shield":
                    return "+" + amount.ToString("0.##");
                case "reload":
                case "cooldown":
                case "control":
                    return "-" + (amount * 100f).ToString("0.#") + "%";
                default:
                    return "+" + (amount * 100f).ToString("0.#") + "%";
            }
        }

        private static string UpgradeFallbackIcon(string effect)
        {
            switch (effect)
            {
                case "hull":
                case "armor":
                case "shield": return "status.shield";
                case "damage":
                case "mainGun": return "weapon.cannon";
                case "reload": return "weapon.secondary";
                case "range": return "weapon.beam";
                case "accuracy": return "sensor.active";
                case "speed":
                case "engine": return "status.propulsion";
                case "cooldown":
                case "control": return "skill.wingman";
                default: return "weapon.cannon";
            }
        }

        private static void DrawIcon(Rect rect, Texture2D texture, Color tint)
        {
            if (texture == null) return;
            Color previous = GUI.color;
            GUI.color = tint;
            GUI.DrawTexture(rect, texture);
            GUI.color = previous;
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
            return RepairRoleText(ship.AssignedRole) + "（" + SquadLabel(ship.SquadIndex) + "）";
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

        // ---- 技能升级页（可扩展技能树）----

        private void DrawSkillTreePage(float w, float h)
        {
            var tree = Controller.SkillTree;
            var panel = new Rect(20f, ContentTop, w - 40f, h - ContentTop - 20f);
            Fill(panel, _panelColor);
            Fill(new Rect(panel.x, panel.y, 3f, panel.height), _accentColor);
            GUI.Label(new Rect(panel.x + 18f, panel.y + 12f, panel.width - 36f, 26f),
                tree == null ? "技能升级" : "技能升级 · " + (string.IsNullOrEmpty(tree.Name) ? "舰队技能树" : tree.Name),
                _sectionStyle);
            if (tree == null)
            {
                GUI.Label(new Rect(panel.x + 18f, panel.y + 46f, panel.width - 36f, 40f),
                    "技能树服务未装载。", _bodyStyle);
                return;
            }
            GUI.Label(new Rect(panel.x + 18f, panel.y + 38f, panel.width - 36f, 20f),
                "技能点 " + tree.SkillPoints +
                "    胜利 +3 · 失败 +1    点击左侧技能图标查看技能卡片并学习；增益按「全舰队 / 护航舰 / 主舰」作用",
                _labelStyle);

            float treeTop = panel.y + 62f;
            var nodes = tree.Nodes ?? new SkillNodeView[0];
            if (nodes.Length == 0)
            {
                GUI.Label(new Rect(panel.x + 18f, treeTop + 6f, panel.width - 36f, 26f),
                    "技能树暂无可升级节点。", _bodyStyle);
                return;
            }

            // 建立树结构：按 parentId 建边，深度决定列（根在最左），叶子决定行，父节点居中对齐子节点。
            var indexById = new Dictionary<string, int>(System.StringComparer.Ordinal);
            for (int i = 0; i < nodes.Length; i++)
                if (nodes[i] != null && !string.IsNullOrEmpty(nodes[i].Id)) indexById[nodes[i].Id] = i;
            var childLists = new List<int>[nodes.Length];
            for (int i = 0; i < childLists.Length; i++) childLists[i] = new List<int>();
            var roots = new List<int>();
            int maxDepth = 0;
            for (int i = 0; i < nodes.Length; i++)
            {
                var node = nodes[i];
                if (node == null) continue;
                if (node.Depth > maxDepth) maxDepth = node.Depth;
                int parentIndex;
                if (!string.IsNullOrEmpty(node.ParentId) &&
                    indexById.TryGetValue(node.ParentId, out parentIndex))
                    childLists[parentIndex].Add(i);
                else roots.Add(i);
            }
            var rowOf = new float[nodes.Length];
            for (int i = 0; i < rowOf.Length; i++) rowOf[i] = -1f;
            var visiting = new HashSet<int>();
            int leafCursor = 0;
            foreach (int root in roots)
                AssignSkillTreeRow(root, childLists, rowOf, ref leafCursor, visiting);
            // 孤立/环状节点兜底分配一行，保证数据异常时也能绘制而不是重叠在 0 行。
            for (int i = 0; i < nodes.Length; i++)
                if (nodes[i] != null && rowOf[i] < 0f) rowOf[i] = leafCursor++;
            int rowCount = Mathf.Max(1, leafCursor);

            // 左侧只用图标构成树，右侧为点击后出现的技能卡片；两者自适应当前面板，无需滚动或缩放。
            float canvasH = panel.y + panel.height - treeTop - 12f;
            float cardW = Mathf.Clamp(panel.width * 0.28f, 310f, 420f);
            float treeW = panel.width - cardW - 40f;
            var treeRect = new Rect(panel.x + 14f, treeTop, treeW, canvasH);
            var cardRect = new Rect(panel.x + panel.width - cardW - 16f, treeTop, cardW, canvasH);
            Fill(treeRect, new Color(0.028f, 0.04f, 0.062f, 1f));
            Fill(new Rect(cardRect.x - 10f, cardRect.y, 1f, cardRect.height),
                new Color(0.16f, 0.25f, 0.36f, 0.8f));

            int columns = maxDepth + 1;
            const float padX = 42f;
            const float padY = 26f;
            float sizeByW = treeW / Mathf.Max(1, columns * 2.2f);
            float sizeByH = canvasH / Mathf.Max(1f, rowCount * 1.75f);
            float iconSize = Mathf.Clamp(Mathf.Min(sizeByW, sizeByH), 40f, 76f);
            float maxColGap = columns > 1
                ? (treeW - padX * 2f - columns * iconSize) / (columns - 1) : 0f;
            float colGap = Mathf.Clamp(Mathf.Min(230f, maxColGap), 44f, 230f);
            float totalW = columns * iconSize + (columns - 1) * colGap;
            float rowGap = rowCount > 1
                ? (canvasH - padY * 2f - iconSize) / (rowCount - 1) : 0f;
            rowGap = Mathf.Clamp(rowGap, 18f, 150f);
            float totalH = iconSize + (rowCount - 1) * rowGap;
            float startX = treeRect.x + (treeRect.width - totalW) * 0.5f;
            float startY = treeRect.y + Mathf.Max(0f, (treeRect.height - totalH) * 0.5f);

            var rects = new Rect[nodes.Length];
            for (int i = 0; i < nodes.Length; i++)
            {
                var node = nodes[i];
                if (node == null) continue;
                rects[i] = new Rect(
                    startX + node.Depth * (iconSize + colGap),
                    startY + rowOf[i] * rowGap,
                    iconSize, iconSize);
            }

            // 先画连接线，再画图标（图标按钮覆盖线端，视觉更整洁）。
            for (int i = 0; i < nodes.Length; i++)
            {
                var node = nodes[i];
                if (node == null || string.IsNullOrEmpty(node.ParentId)) continue;
                int parentIndex;
                if (!indexById.TryGetValue(node.ParentId, out parentIndex)) continue;
                if (nodes[parentIndex] == null) continue;
                var parentRect = rects[parentIndex];
                var childRect = rects[i];
                Color branchColor = SkillBranchColor(node.Branch);
                bool available = nodes[parentIndex].Level > 0;
                Color edgeColor = available
                    ? new Color(branchColor.r, branchColor.g, branchColor.b, node.Level > 0 ? 0.95f : 0.62f)
                    : new Color(0.32f, 0.38f, 0.46f, 0.35f);
                float x1 = parentRect.x + parentRect.width;
                float y1 = parentRect.y + parentRect.height * 0.5f;
                float x2 = childRect.x;
                float y2 = childRect.y + childRect.height * 0.5f;
                float midX = (x1 + x2) * 0.5f;
                Fill(new Rect(x1, y1 - 1f, Mathf.Max(1f, midX - x1), 2f), edgeColor);
                Fill(new Rect(midX - 1f, Mathf.Min(y1, y2), 2f, Mathf.Abs(y2 - y1)), edgeColor);
                Fill(new Rect(midX, y2 - 1f, Mathf.Max(1f, x2 - midX), 2f), edgeColor);
            }

            for (int i = 0; i < nodes.Length; i++)
            {
                var node = nodes[i];
                if (node == null) continue;
                var tile = rects[i];
                bool learned = node.Level > 0;
                bool selected = _selectedSkillNodeId == node.Id;
                if (GUI.Button(tile, "", selected ? _cardSelectedStyle : node.Unlocked ? _cardStyle : _cardLockedStyle))
                    _selectedSkillNodeId = node.Id;

                Color branchColor = SkillBranchColor(node.Branch);
                Color borderColor = selected ? Color.white :
                    learned ? branchColor :
                    node.Unlocked ? new Color(branchColor.r, branchColor.g, branchColor.b, 0.72f) :
                    new Color(0.28f, 0.33f, 0.4f, 0.9f);
                float borderWidth = selected ? 3f : learned ? 2.5f : 1.5f;
                Fill(new Rect(tile.x, tile.y, tile.width, borderWidth), borderColor);
                Fill(new Rect(tile.x, tile.y + tile.height - borderWidth, tile.width, borderWidth), borderColor);
                Fill(new Rect(tile.x, tile.y, borderWidth, tile.height), borderColor);
                Fill(new Rect(tile.x + tile.width - borderWidth, tile.y, borderWidth, tile.height), borderColor);
                if (learned)
                    Fill(new Rect(tile.x + tile.width - 13f, tile.y + 5f, 7f, 7f), branchColor);

                var icon = Controller.Icons.Resolve(
                    string.IsNullOrEmpty(node.IconId) ? "skill.wingman" : node.IconId,
                    "skill.wingman", BattleIconStyle.Solid);
                float iconPad = iconSize * 0.18f;
                DrawIcon(new Rect(tile.x + iconPad, tile.y + iconPad,
                    tile.width - iconPad * 2f, tile.height - iconPad * 2f), icon,
                    node.Unlocked ? Color.white : new Color(0.42f, 0.46f, 0.52f, 0.85f));
                if (node.MaxLevel > 1)
                {
                    for (int pip = 0; pip < node.MaxLevel; pip++)
                    {
                        var pipRect = new Rect(tile.x + 6f + pip * 7f, tile.y + tile.height - 10f, 5f, 5f);
                        Fill(pipRect, pip < node.Level ? branchColor
                            : new Color(0.16f, 0.21f, 0.29f, 0.95f));
                    }
                }
                if (node.Scope != SkillScope.Fleet)
                {
                    var badge = new Rect(tile.x + 4f, tile.y + 4f, 17f, 15f);
                    Fill(badge, node.Scope == SkillScope.Escort
                        ? new Color(0.95f, 0.80f, 0.32f, 1f)
                        : new Color(0.74f, 0.56f, 1f, 1f));
                    GUI.Label(new Rect(badge.x, badge.y - 1f, badge.width, badge.height),
                        node.Scope == SkillScope.Escort ? "护" : "旗", _badgeStyle);
                }
            }

            // 右侧技能卡片：点击图标后显示介绍与学习按钮。
            var selectedNode = FindSkillNode(nodes, _selectedSkillNodeId);
            if (selectedNode == null)
            {
                Fill(cardRect, _panelAltColor);
                Fill(new Rect(cardRect.x, cardRect.y, 4f, cardRect.height), _accentColor);
                GUI.Label(new Rect(cardRect.x + 22f, cardRect.y + 22f, cardRect.width - 44f, 26f),
                    "技能卡片", _sectionStyle);
                GUI.Label(new Rect(cardRect.x + 22f, cardRect.y + 60f, cardRect.width - 44f, 70f),
                    "点击左侧技能树图标，\n查看技能介绍并消耗技能点学习。", _bodyStyle);

                var branches = new List<string>();
                foreach (var node in nodes)
                {
                    if (node == null) continue;
                    string branch = string.IsNullOrEmpty(node.Branch) ? "其他" : node.Branch;
                    if (!branches.Contains(branch)) branches.Add(branch);
                }
                float legendY = cardRect.y + cardRect.height - 22f - branches.Count * 24f;
                GUI.Label(new Rect(cardRect.x + 22f, legendY - 24f, cardRect.width - 44f, 18f),
                    "分支颜色图例", _smallStyle);
                foreach (var branch in branches)
                {
                    Fill(new Rect(cardRect.x + 22f, legendY + 3f, 12f, 12f), SkillBranchColor(branch));
                    GUI.Label(new Rect(cardRect.x + 42f, legendY, cardRect.width - 64f, 18f), branch, _smallStyle);
                    legendY += 24f;
                }
                return;
            }

            bool selectedMaxed = selectedNode.Level >= selectedNode.MaxLevel;
            string selectedScope = SkillScopeLabel(selectedNode.Scope);
            string selectedRole = SkillTargetRoleLabel(selectedNode.TargetRole);
            Color selectedBranchColor = SkillBranchColor(selectedNode.Branch);
            Fill(cardRect, _panelAltColor);
            Fill(new Rect(cardRect.x, cardRect.y, 4f, cardRect.height), selectedBranchColor);
            if (GUI.Button(new Rect(cardRect.x + cardRect.width - 74f, cardRect.y + 12f, 58f, 24f),
                    "关闭", _cardStyle))
                _selectedSkillNodeId = null;

            var selectedIcon = Controller.Icons.Resolve(
                string.IsNullOrEmpty(selectedNode.IconId) ? "skill.wingman" : selectedNode.IconId,
                "skill.wingman", BattleIconStyle.Solid);
            DrawIcon(new Rect(cardRect.x + 20f, cardRect.y + 18f, 54f, 54f), selectedIcon,
                selectedNode.Unlocked ? Color.white : new Color(0.42f, 0.46f, 0.52f, 0.85f));
            GUI.Label(new Rect(cardRect.x + 86f, cardRect.y + 16f, cardRect.width - 170f, 24f),
                selectedNode.Name ?? selectedNode.Id, _detailTitleStyle);
            GUI.Label(new Rect(cardRect.x + 86f, cardRect.y + 42f, cardRect.width - 170f, 18f),
                (string.IsNullOrEmpty(selectedNode.Branch) ? "技能" : selectedNode.Branch) + "分支 · " +
                selectedScope + (string.IsNullOrEmpty(selectedRole) ? "" : " · " + selectedRole) +
                " · " + (selectedNode.MaxLevel > 1 ? selectedNode.MaxLevel + " 级" : "单次学习"),
                _smallStyle);
            Fill(new Rect(cardRect.x + 20f, cardRect.y + 84f, cardRect.width - 40f, 1f),
                new Color(0.2f, 0.3f, 0.4f, 0.7f));
            GUI.Label(new Rect(cardRect.x + 20f, cardRect.y + 98f, cardRect.width - 40f, 84f),
                string.IsNullOrEmpty(selectedNode.Description) ? string.Empty : selectedNode.Description, _bodyStyle);
            GUI.Label(new Rect(cardRect.x + 20f, cardRect.y + 190f, cardRect.width - 40f, 20f),
                "效果：" + (string.IsNullOrEmpty(selectedNode.EffectText) ? "—" : selectedNode.EffectText), _labelStyle);

            float statusY = cardRect.y + 224f;
            if (selectedMaxed)
            {
                GUI.Label(new Rect(cardRect.x + 20f, statusY, cardRect.width - 40f, 20f),
                    "状态：已满级（Lv " + selectedNode.Level + "/" + selectedNode.MaxLevel +
                    "）· 作用于" + selectedScope, _labelStyle);
            }
            else if (!selectedNode.Unlocked)
            {
                GUI.Label(new Rect(cardRect.x + 20f, statusY, cardRect.width - 40f, 20f),
                    "状态：未解锁", _labelStyle);
                GUI.Label(new Rect(cardRect.x + 20f, statusY + 24f, cardRect.width - 40f, 20f),
                    "需要先学习前置：" + SkillNodeName(nodes, selectedNode.ParentId), _smallStyle);
            }
            else
            {
                GUI.Label(new Rect(cardRect.x + 20f, statusY, cardRect.width - 40f, 20f),
                    (selectedNode.Level > 0
                        ? "当前 Lv " + selectedNode.Level + "/" + selectedNode.MaxLevel + " · " : "") +
                    "下一级消耗 " + selectedNode.NextCost + " 技能点（当前 " + tree.SkillPoints + "）", _labelStyle);
            }
            if (!string.IsNullOrEmpty(Controller.SkillMessage))
                GUI.Label(new Rect(cardRect.x + 20f, statusY + 58f, cardRect.width - 40f, 20f),
                    Controller.SkillMessage, _warnStyle);

            var learnButton = new Rect(cardRect.x + 20f, cardRect.y + cardRect.height - 48f,
                cardRect.width - 40f, 34f);
            if (selectedMaxed)
            {
                Fill(learnButton, new Color(0.10f, 0.17f, 0.15f, 1f));
                GUI.Label(learnButton, "已满级", _centerStyle);
            }
            else if (selectedNode.CanUpgrade)
            {
                if (GUI.Button(learnButton,
                        (selectedNode.Level > 0 ? "升级" : "学习") +
                        "（消耗 " + selectedNode.NextCost + " 技能点）", _primaryStyle))
                    Controller.UpgradeSkillNode(selectedNode.Id);
            }
            else
            {
                Fill(learnButton, new Color(0.11f, 0.13f, 0.16f, 1f));
                string reason = !selectedNode.Unlocked ? "未解锁" :
                    string.IsNullOrEmpty(selectedNode.Reason) ? "技能点不足" : selectedNode.Reason;
                GUI.Label(learnButton, reason, _centerStyle);
            }
        }

        private static SkillNodeView FindSkillNode(SkillNodeView[] nodes, string nodeId)
        {
            if (nodes == null || string.IsNullOrEmpty(nodeId)) return null;
            foreach (var node in nodes)
                if (node != null && node.Id == nodeId) return node;
            return null;
        }

        private static float AssignSkillTreeRow(int index, List<int>[] children, float[] rowOf,
            ref int leafCursor, HashSet<int> visiting)
        {
            if (rowOf[index] >= 0f) return rowOf[index];
            if (!visiting.Add(index))
            {
                rowOf[index] = leafCursor++;
                return rowOf[index];
            }
            float row;
            if (children[index] != null && children[index].Count > 0)
            {
                float sum = 0f;
                int count = 0;
                foreach (int child in children[index])
                {
                    sum += AssignSkillTreeRow(child, children, rowOf, ref leafCursor, visiting);
                    count++;
                }
                row = count > 0 ? sum / count : leafCursor++;
            }
            else
            {
                row = leafCursor++;
            }
            rowOf[index] = row;
            visiting.Remove(index);
            return row;
        }

        private Color SkillBranchColor(string branch)
        {
            switch (branch)
            {
                case "火力": return new Color(1f, 0.55f, 0.30f, 1f);
                case "防护": return new Color(0.36f, 0.86f, 0.62f, 1f);
                case "机动": return new Color(0.52f, 0.62f, 1f, 1f);
                case "护航": return new Color(0.95f, 0.80f, 0.32f, 1f);
                default: return _accentColor;
            }
        }

        private static string SkillScopeLabel(SkillScope scope)
        {
            switch (scope)
            {
                case SkillScope.Escort: return "护航舰";
                case SkillScope.Flagship: return "主舰";
                default: return "全舰队";
            }
        }

        private static string SkillTargetRoleLabel(SkillTargetRole role)
        {
            switch (role)
            {
                case SkillTargetRole.Main: return "主炮";
                case SkillTargetRole.Secondary: return "副炮";
                default: return string.Empty;
            }
        }

        private static string SkillNodeName(SkillNodeView[] nodes, string nodeId)
        {
            if (nodes == null || string.IsNullOrEmpty(nodeId)) return "-";
            foreach (var node in nodes)
                if (node != null && node.Id == nodeId)
                    return string.IsNullOrEmpty(node.Name) ? node.Id : node.Name;
            return nodeId;
        }

        // ---- 战舰维修页 ----

        /// <summary>舰队商店页：显示护航舰商品、价格、仓储容量与不可购买原因。</summary>
        private void DrawShopPage(float w, float h)
        {
            var shop = Controller.Shop;
            var panel = new Rect(20f, ContentTop, w - 40f, h - ContentTop - 20f);
            Fill(panel, _panelColor);
            Fill(new Rect(panel.x, panel.y, 3f, panel.height), _accentColor);
            GUI.Label(new Rect(panel.x + 22f, panel.y + 14f, panel.width - 44f, 28f), "舰队商店", _detailTitleStyle);
            GUI.Label(new Rect(panel.x + 22f, panel.y + 44f, panel.width - 44f, 18f),
                "用信用点与合金补充护航舰；仓库容量不足时先在技能树学习「护航仓储」", _smallStyle);

            if (shop == null)
            {
                GUI.Label(new Rect(panel.x + 22f, panel.y + 84f, panel.width - 44f, 24f),
                    "商店服务未装载。", _bodyStyle);
                return;
            }

            float storageW = Mathf.Clamp(panel.width * 0.28f, 210f, 320f);
            var storageCard = new Rect(panel.x + panel.width - storageW - 22f, panel.y + 14f,
                storageW, 64f);
            Fill(storageCard, _panelAltColor);
            Fill(new Rect(storageCard.x, storageCard.y, 3f, storageCard.height), _goodColor);
            GUI.Label(new Rect(storageCard.x + 14f, storageCard.y + 8f, storageCard.width - 28f, 18f),
                "护航仓储   " + shop.EscortStorageUsed + " / " + shop.EscortStorageCapacity, _labelStyle);
            var storageBar = new Rect(storageCard.x + 14f, storageCard.y + 30f, storageCard.width - 28f, 4f);
            Fill(storageBar, new Color(0.03f, 0.045f, 0.075f, 1f));
            float storagePct = shop.EscortStorageCapacity > 0
                ? Mathf.Clamp01(shop.EscortStorageUsed / (float)shop.EscortStorageCapacity) : 0f;
            if (storagePct > 0f)
                Fill(new Rect(storageBar.x, storageBar.y, storageBar.width * storagePct, storageBar.height),
                    storagePct >= 1f ? _warnColor : _accentColor);
            if (GUI.Button(new Rect(storageCard.x + 14f, storageCard.y + 38f, 110f, 20f),
                    "扩容 → 技能升级", _chipSelectedStyle))
                _tab = MainTab.SkillTree;

            float y = panel.y + 88f;
            if (!string.IsNullOrEmpty(Controller.ShopMessage))
            {
                var banner = new Rect(panel.x + 22f, y, panel.width - 44f, 26f);
                Fill(banner, new Color(0.12f, 0.16f, 0.20f, 1f));
                Fill(new Rect(banner.x, banner.y, 3f, banner.height), _warnColor);
                GUI.Label(new Rect(banner.x + 10f, banner.y + 4f, banner.width - 20f, 18f),
                    Controller.ShopMessage, _warnStyle);
                y += 34f;
            }
            if (shop.Items == null || shop.Items.Length == 0)
            {
                GUI.Label(new Rect(panel.x + 22f, y + 8f, panel.width - 44f, 24f),
                    "商店暂时没有商品。", _bodyStyle);
                return;
            }

            var list = new Rect(panel.x + 14f, y, panel.width - 28f,
                Mathf.Max(100f, panel.y + panel.height - y - 14f));
            float listW = list.width - 18f;
            int cols = listW >= 860f ? 2 : 1;
            const float gap = 16f;
            const float cardH = 204f;
            float cardW = (listW - gap * (cols - 1)) / cols;
            int rows = (shop.Items.Length + cols - 1) / cols;
            float contentH = Mathf.Max(list.height, rows * (cardH + gap) + gap);
            // 商店复用技能卡片的滚动状态字段之前先使用独立局部滚动，避免切页互相带动。
            _shopScroll = GUI.BeginScrollView(list, _shopScroll, new Rect(0f, 0f, listW, contentH));
            for (int i = 0; i < shop.Items.Length; i++)
            {
                var item = shop.Items[i];
                if (item == null) continue;
                int col = i % cols;
                int row = i / cols;
                var card = new Rect(col * (cardW + gap), row * (cardH + gap), cardW, cardH);
                Fill(card, _panelAltColor);
                Fill(new Rect(card.x, card.y, 3f, card.height),
                    item.CanBuy ? _goodColor : new Color(0.34f, 0.40f, 0.48f, 1f));

                Texture2D icon = !string.IsNullOrEmpty(item.DefinitionId)
                    ? Controller.Icons.Ship(new ContentId(item.DefinitionId), false, BattleIconStyle.Solid)
                    : Controller.Icons.Resolve(item.IconId, "ship.hull_fill_mask", BattleIconStyle.Solid);
                DrawIcon(new Rect(card.x + 20f, card.y + 20f, 64f, 64f), icon,
                    item.CanBuy ? Color.white : new Color(0.55f, 0.60f, 0.68f, 0.9f));
                GUI.Label(new Rect(card.x + 102f, card.y + 16f, card.width - 122f, 26f),
                    item.Name ?? item.Id, _detailTitleStyle);
                GUI.Label(new Rect(card.x + 102f, card.y + 46f, card.width - 122f, 40f),
                    item.Description ?? string.Empty, _bodyStyle);
                GUI.Label(new Rect(card.x + 102f, card.y + 92f, card.width - 122f, 20f),
                    "信用点 " + item.Credits + "   ·   合金 " + item.Alloy, _labelStyle);
                GUI.Label(new Rect(card.x + 102f, card.y + 114f, card.width - 122f, 18f),
                    "购买后写入护航舰仓库，可在战前编成中安排", _smallStyle);
                if (!item.CanBuy && !string.IsNullOrEmpty(item.Reason))
                    GUI.Label(new Rect(card.x + 102f, card.y + 136f, card.width - 122f, 18f),
                        item.Reason, _warnStyle);

                var button = new Rect(card.x + card.width - 136f, card.y + card.height - 44f, 116f, 32f);
                if (item.CanBuy)
                {
                    if (GUI.Button(button, "购买", _primaryStyle))
                        Controller.BuyShopItem(item.Id);
                }
                else
                {
                    Fill(button, new Color(0.11f, 0.13f, 0.17f, 1f));
                    GUI.Label(button, "不可购买", _smallCenterStyle);
                }
            }
            GUI.EndScrollView();
        }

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
                string repairClass = string.IsNullOrEmpty(ship.ShipClass) ? ship.DefinitionId : ship.ShipClass;
                string text = (selected ? "▶ " : "   ") + ship.Name +
                    "\n   " + repairClass + " · " + SquadLabel(ship.SquadIndex) +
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

            string selectedClass = string.IsNullOrEmpty(selectedShip.ShipClass)
                ? selectedShip.DefinitionId : selectedShip.ShipClass;
            GUI.Label(new Rect(right.x + 18f, y, right.width - 36f, 20f),
                selectedClass + " · " + RepairRoleText(selectedShip.AssignedRole) +
                " · " + SquadLabel(selectedShip.SquadIndex), _smallStyle);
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
                "满血舰与已击毁舰无法维修；维修完成后舰体恢复 100%，战备状态回到完好。\n" +
                "已击毁舰船保留在武器库中，但不可出击、升级或维修。\n" +
                "护航舰的最大舰体按战斗内护航舰体加成计算（驱逐舰舰体 ×2.5），并叠加装备与技能树血量强化。", _bodyStyle);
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

        private static string SquadLabel(int index) => index < 0 ? "公共储备" : "分队 " + (index + 1);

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

        // ---- 世界投影星图 ----

        private static readonly string[] ChartTabs = { "星图", "战舰升级", "技能升级", "战舰维修", "资源采集" };

        private void DrawChartHeader(StarMapSnapshot map, float w)
        {
            Fill(new Rect(0, 0, w, 64), Glass);
            Fill(new Rect(0, 63, w, 1), _lineColor);
            float slot = Mathf.Min(110f, w * 0.116f);
            float start = w - slot * 5;
            bool wide = w >= 880;
            if (wide)
            {
                var center = new Vector2(38, 32);
                DrawGlow(center, 86, new Color(0.15f, 0.65f, 1f, 0.38f));
                DrawRing(center, 40, Ice);
                DrawDiamond(center, 14, Ice);
                DrawDiamond(center + new Vector2(14, -14), 7, Gold);
            }
            float left = wide ? 74 : 12;
            GUI.Label(new Rect(left, 7, start - left - 6, 28), map.Title ?? "星图", _mapHeading);
            GUI.Label(new Rect(left, 35, start - left - 6, 22),
                "当前位置   /   " + NodeName(map, map.CurrentSystemId.ToString()), _mapCaption);

            void Stat(int i, string title, int value)
            {
                float x = start + i * slot;
                Fill(new Rect(x, 15, 1, 34), _lineColor);
                GUI.Label(new Rect(x + 10, 9, slot - 10, 18), title, _mapCaption);
                GUI.Label(new Rect(x + 10, 27, slot - 10, 28), value.ToString(), _mapHeading);
            }
            Stat(0, "信用点", map.Credits);
            Stat(1, "合金", map.Alloy);
            Stat(2, "技能点", map.SkillPoints);
            Stat(3, "军功", map.Merit);
            Stat(4, "在编舰", map.FleetShips);

            float step = Mathf.Min(124, (w - 156) / 5);
            for (int i = 0; i < ChartTabs.Length; i++)
            {
                var tab = new Rect(16 + i * step, 72, step - 4, 32);
                if (GUI.Button(tab, ChartTabs[i], _mapButton)) _tab = (MainTab)i;
                if (i == 0) Fill(new Rect(tab.x, tab.yMax - 2, tab.width, 2), Ice);
            }
            if (w >= 1080)
                GUI.Label(new Rect(656, 77, w - 810, 22), map.Subtitle ?? "", _mapCaption);
            int available = 0;
            if (map.Missions != null)
                foreach (var m in map.Missions) if (m.Available) available++;
            if (GUI.Button(new Rect(w - 140, 72, 124, 32),
                _missionsCollapsed ? "任务清单  " + available + " 可接" : "收起任务清单  ›", _mapButton))
            {
                _missionsCollapsed = !_missionsCollapsed;
            }
        }

        private static float BriefWidth(float w) => Mathf.Min(w * 0.48f, Mathf.Clamp(w * 0.29f, 328, 430));

        // 固定投影与界面层独立。面板显隐只影响遮挡和输入，不参与相机计算。
        private static Rect ChartBounds(float w, float h) =>
            new Rect(16, ContentTop, Mathf.Max(1, w - 32), Mathf.Max(1, h - ContentTop - 56));

        private static Rect MissionBounds(float w, float h) =>
            new Rect(w - BriefWidth(w) - 16, ContentTop, BriefWidth(w), Mathf.Max(1, h - ContentTop - 12));

        private void DrawMapPanel(StarMapSnapshot map, float w, float h)
        {
            Rect chart = ChartBounds(w, h);
            Rect panel = MissionBounds(w, h);
            Rect info = new Rect(chart.x + 8, chart.y + 8, 150, 28);
            var mouse = Event.current.mousePosition;
            var expanded = new Rect(info.x, info.y, Mathf.Min(410, panel.x - info.x - 8), 70);
            _infoExpanded = (_infoExpanded ? expanded : info).Contains(mouse);
            if (_infoExpanded) info = expanded;
            bool blocked = _infoExpanded || (!_missionsCollapsed && panel.Contains(mouse));
            var basis = ComputeBaseMapView(map, chart);
            ResetMapViewIfNeeded(map, chart, basis);
            if (!blocked) HandleMapZoom(chart, basis);
            var view = ApplyMapZoom(basis);
            if (!blocked || _mapDragging)
                HandleMapInput(map, chart, basis, view);
            else
                _hoverMissionKey = _hoverNodeId = null;

            if (Event.current.type == EventType.Repaint)
            {
                if (_galaxyTexture == null || _nebulaSeed != map.WorldSeed)
                {
                    if (_galaxyTexture != null) Destroy(_galaxyTexture);
                    _nebulaSeed = map.WorldSeed;
                    _galaxyTexture = BuildNebula(_nebulaSeed);
                }
                var sky = new Rect(0, 0, w, h);
                GUI.DrawTexture(sky, _galaxyTexture, ScaleMode.ScaleAndCrop);
                DrawMapVignette(sky);
                DrawChartLayers(map, chart, view);
                Fill(info, Glass);
                GUI.Label(new Rect(info.x + 8, info.y + 4, info.width - 12, 20),
                    "星区信息   /   " + (map.Nodes?.Length ?? 0) + " 星系", _mapCaption);
                if (_infoExpanded)
                {
                    GUI.Label(new Rect(info.x + 8, info.y + 24, info.width - 12, 20), map.Subtitle ?? "", _mapCaption);
                    GUI.Label(new Rect(info.x + 8, info.y + 44, info.width - 12, 20),
                        $"{map.MapId}    X {view.MinX:0} … {view.MaxX:0}    Z {view.MinZ:0} … {view.MaxZ:0}", _subtitleStyle);
                }
            }
            // 操作条常驻左下，任务面板展开时同样可用。
            var footer = chart;
            footer.xMax = panel.x - 12;
            DrawMapFooter(map, footer, basis);
        }

        private void DrawChartLayers(StarMapSnapshot map, Rect chart, MapView view)
        {
            // 地图内容统一裁剪在 chart 内：后续图层放在以 chart 为原点的 Group 中，
            // 坐标使用局部 chart/view，避免缩放平移后光晕、连线、节点与标签溢出边框。
            GUI.BeginGroup(chart);
            var localChart = new Rect(0f, 0f, chart.width, chart.height);
            var localView = view;
            localView.Chart = localChart;
            DrawMapFrame(localChart);
            DrawMapGrid(map, localChart, localView);
            DrawStellarSystems(map, localChart, localView);
            DrawRoutes(map, localChart, localView);
            DrawNodes(map, localChart, localView);
            DrawMissionMarkers(map, localChart, localView);
            DrawMapTooltip(map, localChart, localView);
            GUI.EndGroup();
        }

        private void ResetMapViewIfNeeded(StarMapSnapshot map, Rect chart, MapView baseView)
        {
            if (_mapFocusValid && _mapFocusMapId == map.MapId) return;
            _mapZoom = 1f;
            _mapFocusX = (baseView.MinX + baseView.MaxX) * 0.5f;
            _mapFocusZ = (baseView.MinZ + baseView.MaxZ) * 0.5f;
            _mapFocusMapId = map.MapId;
            _mapFocusValid = true;
        }

        private void HandleMapZoom(Rect chart, MapView baseView)
        {
            var evt = Event.current;
            if (evt == null || evt.type != EventType.ScrollWheel) return;
            Vector2 mouse = evt.mousePosition;
            if (!chart.Contains(mouse)) return;
            float delta = evt.delta.y;
            if (Mathf.Abs(delta) < 0.0001f) return;

            float oldZoom = Mathf.Clamp(_mapZoom, 1f, MaxMapZoom);
            // 滚轮方向：向下滚放大，向上滚缩小。
            float factor = delta > 0f ? 1f / 1.18f : 1.18f;
            float newZoom = Mathf.Clamp(oldZoom * factor, 1f, MaxMapZoom);
            if (Mathf.Abs(newZoom - oldZoom) < 0.0001f) { evt.Use(); return; }

            MapView oldView = ApplyMapZoom(baseView);
            float fx = Mathf.Clamp01((mouse.x - chart.x) / Mathf.Max(1f, chart.width));
            float fy = Mathf.Clamp01((mouse.y - chart.y) / Mathf.Max(1f, chart.height));
            float wx = oldView.MinX + fx * (oldView.MaxX - oldView.MinX);
            float wz = oldView.MaxZ - fy * (oldView.MaxZ - oldView.MinZ);
            float bw = Mathf.Max(0.001f, baseView.MaxX - baseView.MinX);
            float bh = Mathf.Max(0.001f, baseView.MaxZ - baseView.MinZ);
            float ww = bw / newZoom;
            float wh = bh / newZoom;
            float minX = wx - fx * ww;
            float maxZ = wz + fy * wh;
            if (minX < baseView.MinX) minX = baseView.MinX;
            if (minX + ww > baseView.MaxX) minX = baseView.MaxX - ww;
            if (maxZ > baseView.MaxZ) maxZ = baseView.MaxZ;
            if (maxZ - wh < baseView.MinZ) maxZ = baseView.MinZ + wh;

            _mapZoom = newZoom;
            _mapFocusX = minX + ww * 0.5f;
            _mapFocusZ = maxZ - wh * 0.5f;
            _mapFocusValid = true;
            evt.Use();
        }

        private MapView ApplyMapZoom(MapView baseView)
        {
            float zoom = Mathf.Clamp(_mapZoom, 1f, MaxMapZoom);
            if (zoom <= 1.0001f) return baseView;
            float bw = baseView.MaxX - baseView.MinX;
            float bh = baseView.MaxZ - baseView.MinZ;
            float ww = bw / zoom;
            float wh = bh / zoom;
            float cx = _mapFocusValid ? _mapFocusX : (baseView.MinX + baseView.MaxX) * 0.5f;
            float cz = _mapFocusValid ? _mapFocusZ : (baseView.MinZ + baseView.MaxZ) * 0.5f;
            cx = Mathf.Clamp(cx, baseView.MinX + ww * 0.5f, baseView.MaxX - ww * 0.5f);
            cz = Mathf.Clamp(cz, baseView.MinZ + wh * 0.5f, baseView.MaxZ - wh * 0.5f);
            return new MapView
            {
                Chart = baseView.Chart,
                UseWorld = baseView.UseWorld,
                MinX = cx - ww * 0.5f,
                MaxX = cx + ww * 0.5f,
                MinZ = cz - wh * 0.5f,
                MaxZ = cz + wh * 0.5f,
                Scale = baseView.Scale * zoom
            };
        }

        private static void ClampMapFocus(MapView baseView, float zoom,
            ref float cx, ref float cz)
        {
            float bw = baseView.MaxX - baseView.MinX;
            float bh = baseView.MaxZ - baseView.MinZ;
            float ww = bw / Mathf.Max(1f, zoom);
            float wh = bh / Mathf.Max(1f, zoom);
            cx = Mathf.Clamp(cx, baseView.MinX + ww * 0.5f, baseView.MaxX - ww * 0.5f);
            cz = Mathf.Clamp(cz, baseView.MinZ + wh * 0.5f, baseView.MaxZ - wh * 0.5f);
        }

        private void HandleMapInput(StarMapSnapshot map, Rect chart, MapView baseView, MapView view)
        {
            var evt = Event.current;
            if (evt == null) return;

            // 鼠标拖动平移：按下时记录起点与命中候选，松开时未移动才视为点击选择。
            if (evt.type == EventType.MouseUp && evt.button == 0)
            {
                if (_mapDragging)
                {
                    _mapDragging = false;
                    if (!_mapDragMoved) ApplyMapClick(map, _mapPressMissionKey, _mapPressNodeId);
                    _mapPressMissionKey = null;
                    _mapPressNodeId = null;
                    evt.Use();
                }
                return;
            }
            if (_mapDragging && evt.type == EventType.MouseDrag)
            {
                Vector2 m = evt.mousePosition;
                float dx = m.x - _mapDragStart.x;
                float dy = m.y - _mapDragStart.y;
                if (!_mapDragMoved && Mathf.Abs(dx) + Mathf.Abs(dy) >= 4f) _mapDragMoved = true;
                if (_mapDragMoved)
                {
                    float nx = _mapDragFocusX - dx / Mathf.Max(0.0001f, _mapDragScale);
                    float nz = _mapDragFocusZ + dy / Mathf.Max(0.0001f, _mapDragScale);
                    ClampMapFocus(baseView, _mapZoom, ref nx, ref nz);
                    _mapFocusX = nx;
                    _mapFocusZ = nz;
                    _mapFocusValid = true;
                    _hoverMissionKey = null;
                    _hoverNodeId = null;
                }
                evt.Use();
                return;
            }

            Vector2 mouse = evt.mousePosition;
            bool inside = chart.Contains(mouse);
            if (!inside)
            {
                _hoverMissionKey = null;
                _hoverNodeId = null;
                return;
            }

            float bestMissionDist = 20f;
            string hitMission = null;
            if (map.Missions != null)
            {
                foreach (var mission in map.Missions)
                {
                    var p = MissionScreenPosition(map, mission, view);
                    float d = Distance(mouse.x, mouse.y, p.x, p.y);
                    if (d < bestMissionDist) { bestMissionDist = d; hitMission = mission.Key; }
                }
            }
            float bestNodeDist = 30f;
            string hitNode = null;
            if (map.Nodes != null)
            {
                foreach (var node in map.Nodes)
                {
                    var p = NodeScreen(node, view);
                    float d = Distance(mouse.x, mouse.y, p.x, p.y);
                    if (d < bestNodeDist) { bestNodeDist = d; hitNode = node.SystemId; }
                }
            }
            _hoverMissionKey = _mapDragging && _mapDragMoved ? null : hitMission;
            _hoverNodeId = _mapDragging && _mapDragMoved ? null : hitNode;

            if (evt.type == EventType.MouseDown && evt.button == 0)
            {
                _mapDragging = true;
                _mapDragMoved = false;
                _mapDragStart = mouse;
                _mapDragFocusX = _mapFocusValid ? _mapFocusX : (baseView.MinX + baseView.MaxX) * 0.5f;
                _mapDragFocusZ = _mapFocusValid ? _mapFocusZ : (baseView.MinZ + baseView.MaxZ) * 0.5f;
                _mapDragScale = view.Scale;
                _mapPressMissionKey = hitMission;
                _mapPressNodeId = hitNode;
                evt.Use();
            }
        }

        private void ApplyMapClick(StarMapSnapshot map, string missionKey, string nodeId)
        {
            if (!string.IsNullOrEmpty(missionKey))
            {
                _missionsCollapsed = false;
                _selectedKey = missionKey;
                return;
            }
            if (string.IsNullOrEmpty(nodeId) || map.Missions == null) return;
            StarMapMissionView pick = null;
            foreach (var mission in map.Missions)
            {
                if (mission.TargetSystemId != nodeId) continue;
                if (pick == null || (mission.Available && !pick.Available)) pick = mission;
            }
            if (pick != null)
            {
                _missionsCollapsed = false;
                _selectedKey = pick.Key;
            }
        }

        private void DrawMapVignette(Rect chart)
        {
            int bands = 10;
            float stepW = Mathf.Min(42f, chart.width * 0.09f);
            float stepH = Mathf.Min(34f, chart.height * 0.09f);
            for (int i = 0; i < bands; i++)
            {
                float a = 0.30f * (1f - i / (float)bands);
                a *= a;
                float insetW = stepW * i;
                float insetH = stepH * i;
                Color c = new Color(0f, 0f, 0f, a);
                Fill(new Rect(chart.x + insetW, chart.y, stepW, chart.height), c);
                Fill(new Rect(chart.x + chart.width - insetW - stepW, chart.y, stepW, chart.height), c);
                Fill(new Rect(chart.x, chart.y + insetH, chart.width, stepH), c);
                Fill(new Rect(chart.x, chart.y + chart.height - insetH - stepH, chart.width, stepH), c);
            }
        }

        private void DrawMapFrame(Rect chart)
        {
            Color edge = new Color(0.24f, 0.42f, 0.62f, 0.19f);
            Fill(new Rect(chart.x, chart.y, chart.width, 1f), edge);
            Fill(new Rect(chart.x, chart.y + chart.height - 1f, chart.width, 1f), edge);
            Fill(new Rect(chart.x, chart.y, 1f, chart.height), edge);
            Fill(new Rect(chart.x + chart.width - 1f, chart.y, 1f, chart.height), edge);
            Color tick = new Color(0.56f, 0.82f, 1f, 0.8f);
            float l = 20f;
            Fill(new Rect(chart.x, chart.y, l, 1f), tick);
            Fill(new Rect(chart.x, chart.y, 1f, l), tick);
            Fill(new Rect(chart.x + chart.width - l, chart.y, l, 1f), tick);
            Fill(new Rect(chart.x + chart.width - 1f, chart.y, 1f, l), tick);
            Fill(new Rect(chart.x, chart.y + chart.height - 1f, l, 1f), tick);
            Fill(new Rect(chart.x, chart.y + chart.height - l, 1f, l), tick);
            Fill(new Rect(chart.x + chart.width - l, chart.y + chart.height - 1f, l, 1f), tick);
            Fill(new Rect(chart.x + chart.width - 1f, chart.y + chart.height - l, 1f, l), tick);
        }

        private void DrawMapGrid(StarMapSnapshot map, Rect chart, MapView view)
        {
            if (view.Scale <= 0f) return;
            float step = 25f;
            while (step * view.Scale < 64f) step *= 2f;
            while (step * view.Scale > 150f && step > 1f) step *= 0.5f;
            Color grid = new Color(0.26f, 0.42f, 0.62f, 0.14f);
            float startX = (float)System.Math.Ceiling(view.MinX / step) * step;
            for (float wx = startX; wx <= view.MaxX; wx += step)
            {
                float x = view.WorldToX(wx);
                if (x > chart.x + 2f && x < chart.x + chart.width - 2f)
                    Fill(new Rect(x, chart.y, 1f, chart.height), grid);
            }
            float startZ = (float)System.Math.Ceiling(view.MinZ / step) * step;
            for (float wz = startZ; wz <= view.MaxZ; wz += step)
            {
                float y = view.WorldToY(wz);
                if (y > chart.y + 2f && y < chart.y + chart.height - 2f)
                    Fill(new Rect(chart.x, y, chart.width, 1f), grid);
            }

            if (map.Nodes != null)
            {
                foreach (var node in map.Nodes)
                {
                    if (!node.IsCurrent) continue;
                    var p = NodeScreen(node, view);
                    for (int i = 1; i <= 3; i++)
                    {
                        float radius = step * view.Scale * i;
                        if (radius < 36f || radius > Mathf.Min(chart.width, chart.height) * 0.48f) continue;
                        DrawRing(p, radius * 2f, new Color(0.34f, 0.68f, 0.95f, 0.12f));
                    }
                    break;
                }
            }
        }

        private void DrawRoutes(StarMapSnapshot map, Rect chart, MapView view)
        {
            if (map.Nodes == null) return;
            var selected = SelectedMission(map);
            string selectedTarget = selected != null ? selected.TargetSystemId : null;
            for (int i = 0; i < map.Nodes.Length; i++)
            {
                var node = map.Nodes[i];
                if (node.Neighbors == null) continue;
                var p1 = NodeScreen(node, view);
                foreach (var neighbor in node.Neighbors)
                {
                    int index = IndexOf(map, neighbor);
                    if (index < 0 || index == i) continue;
                    // 有些航道只在一端登记，只有已经画过反向边时才跳过。
                    if (index < i && map.Nodes[index].Neighbors != null &&
                        System.Array.IndexOf(map.Nodes[index].Neighbors, node.SystemId) >= 0) continue;
                    var other = map.Nodes[index];
                    var p2 = NodeScreen(other, view);
                    bool highlight = !string.IsNullOrEmpty(selectedTarget) &&
                        (node.SystemId == selectedTarget || other.SystemId == selectedTarget);
                    Color color = highlight
                        ? new Color(0.42f, 0.89f, 1f, 0.96f)
                        : new Color(0.45f, 0.66f, 0.95f, 0.68f);
                    DrawCurvedLane(p1, p2, color, (float)((i * 0.37 + index * 0.23) % 1.0));
                }
            }
        }

        private void DrawCurvedLane(Vector2 a, Vector2 b, Color color, float pulseOffset)
        {
            float dx = b.x - a.x, dy = b.y - a.y;
            float len = Mathf.Sqrt(dx * dx + dy * dy);
            if (len < 1f) return;
            float curve = Mathf.Clamp(len * 0.10f, 6f, 32f);
            float nx = -dy / len, ny = dx / len;
            float cx = (a.x + b.x) * 0.5f + nx * curve;
            float cy = (a.y + b.y) * 0.5f + ny * curve;
            // 用相接的线段描出弧线，避免虚线被误认成一串小星点。
            int steps = Mathf.Clamp(Mathf.CeilToInt(len / 26f), 6, 24);
            Vector2 prev = a;
            Matrix4x4 saved = GUI.matrix;
            float thickness = color.a > 0.9f ? 2.5f : 1.5f;
            for (int i = 1; i <= steps; i++)
            {
                float t = i / (float)steps;
                float u = 1f - t;
                var next = u * u * a + 2f * u * t * new Vector2(cx, cy) + t * t * b;
                var delta = next - prev;
                GUIUtility.RotateAroundPivot(Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg, prev);
                Fill(new Rect(prev.x, prev.y - thickness * 0.5f, delta.magnitude + 0.6f, thickness), color);
                GUI.matrix = saved;
                prev = next;
            }
            float pt = (Time.unscaledTime * 0.11f + pulseOffset) % 1f;
            if (pt < 0f) pt += 1f;
            float pu = 1f - pt;
            float px = pu * pu * a.x + 2f * pu * pt * cx + pt * pt * b.x;
            float py = pu * pu * a.y + 2f * pu * pt * cy + pt * pt * b.y;
            DrawGlow(new Vector2(px, py), 22, color);
            Fill(new Rect(px - 2f, py - 2f, 4f, 4f), new Color(color.r, color.g, color.b, 0.85f));
        }

        // 水平切片估算圆与视口相交的面积。仅放大但镜头没有对准星系时，不显示细节。
        private static float ClusterOpacity(Rect chart, Vector2 center, float radius)
        {
            float area = chart.width * chart.height;
            if (area <= 0 || System.Math.PI * radius * radius <= area * DetailThreshold) return 0;
            float top = Mathf.Max(chart.y, center.y - radius);
            float bottom = Mathf.Min(chart.yMax, center.y + radius);
            if (bottom <= top || center.x + radius <= chart.x || center.x - radius >= chart.xMax) return 0;

            const int slices = 64;
            float step = (bottom - top) / slices;
            float visible = 0;
            for (int i = 0; i < slices; i++)
            {
                float dy = top + (i + 0.5f) * step - center.y;
                float dx = Mathf.Sqrt(Mathf.Max(0, radius * radius - dy * dy));
                float left = Mathf.Max(chart.x, center.x - dx);
                float right = Mathf.Min(chart.xMax, center.x + dx);
                visible += Mathf.Max(0, right - left) * step;
            }
            float t = Mathf.Clamp01((visible / area - DetailThreshold) / DetailFadeRange);
            return t * t * (3 - 2 * t);
        }

        private void DrawStellarSystems(StarMapSnapshot map, Rect chart, MapView view)
        {
            if (map.Nodes == null) return;
            foreach (var node in map.Nodes)
            {
                if (node == null || string.IsNullOrEmpty(node.SystemId)) continue;
                Vector2 center = NodeScreen(node, view);
                float radius = node.ClusterRadiusLightMinutes * view.Scale;
                float opacity = ClusterOpacity(chart, center, radius);
                if (opacity <= 0) continue;
                for (int index = 0; index < node.Stars.Length; index++)
                {
                    var star = node.Stars[index];
                    bool primary = node.PrimaryStar?.Slot == index;
                    // 沿 Y 轴俯视，屏幕向下为负 Z。与战斗共用同一组三维星点。
                    float scale = primary ? view.Scale * node.PrimaryChartScale : view.Scale;
                    var p = center + new Vector2(star.X * scale, -star.Z * scale);
                    if (!chart.Contains(p)) continue;
                    // 给主航点和局部天体留出空间，星点不参与点击命中。
                    float fade = Mathf.Clamp01(((p - center).magnitude - 38) / 22);
                    if (fade <= 0) continue;
                    float brightness = star.Brightness;
                    float size = primary ? 7f : 1.6f + 2.2f * brightness;
                    Color tint = primary ? StarfieldBuilder.PrimaryTint(star.Warmth) : StarfieldBuilder.StellarTint(star.Warmth);
                    tint.a = opacity * fade * (primary ? 1f : 0.52f + 0.42f * brightness);
                    if (primary)
                    {
                        DrawRing(p, 25, tint);
                        GUI.color = new Color(1, 1, 1, tint.a);
                        GUI.Label(new Rect(p.x + 13, p.y - 10, 130, 20),
                            node.PrimaryStar.Name + " · " + node.PrimaryStar.SpectralClass, _mapCaption);
                        GUI.color = Color.white;
                    }
                    DrawGlow(p, size * 4, new Color(tint.r, tint.g, tint.b, tint.a * 0.48f));
                    GUI.DrawTexture(new Rect(p.x - size / 2, p.y - size / 2, size, size),
                        _white, ScaleMode.StretchToFill, true, 0, tint, 0, size / 2);
                }
                if (node.LocalBodies == null || node.LocalBodies.Length == 0 || !chart.Contains(center)) continue;
                float clusterR = 31f;
                Color ringTint = new Color(0.6f, 0.86f, 1f, 0.34f * opacity);
                DrawRing(center, clusterR * 2.7f, ringTint);
                for (int i = 0; i < node.LocalBodies.Length; i++)
                {
                    var body = node.LocalBodies[i];
                    float bx = center.x + body.OffsetX * clusterR;
                    float by = center.y - body.OffsetZ * clusterR;
                    float size = Mathf.Clamp(body.Radius01 * 24f, 1.8f, 4.2f);
                    Color bodyColor = LocalBodyColor(i);
                    bodyColor.a = opacity;
                    DrawGlow(new Vector2(bx, by), size * 4.2f, new Color(bodyColor.r, bodyColor.g, bodyColor.b, 0.30f * opacity));
                    Fill(new Rect(bx - size * 0.5f, by - size * 0.5f, size, size), bodyColor);
                }
            }
        }

        private static Color LocalBodyColor(int index)
        {
            float t = ((index * 37) % 100) / 100f;
            Color warm = new Color(1f, 0.78f, 0.52f, 1f);
            Color cool = new Color(0.68f, 0.84f, 1f, 1f);
            return t < 0.5f
                ? Color.Lerp(warm, cool, t * 2f)
                : Color.Lerp(cool, new Color(0.86f, 0.92f, 1f, 1f), (t - 0.5f) * 2f);
        }

        private void DrawNodes(StarMapSnapshot map, Rect chart, MapView view)
        {
            if (map.Nodes == null) return;
            var selected = SelectedMission(map);
            string selectedTarget = selected != null ? selected.TargetSystemId : null;
            foreach (var node in map.Nodes)
            {
                var p = NodeScreen(node, view);
                bool current = node.IsCurrent;
                bool visited = node.IsVisited || current;
                bool hovered = node.SystemId == _hoverNodeId;
                bool focused = node.SystemId == selectedTarget;

                Color starColor;
                float size;
                StarClassStyle(node.StarClass, out starColor, out size);
                if (!visited && !focused) size *= 0.86f;
                if (current) size *= 1.12f;

                float dim = visited ? 1f : 0.85f;
                Color glow = new Color(starColor.r, starColor.g, starColor.b,
                    0.18f * dim * (focused || hovered ? 1.8f : 1f));
                DrawGlow(p, size * 10f, glow);
                DrawGlow(p, size * 4.8f, new Color(starColor.r, starColor.g, starColor.b, 0.62f * dim));
                DrawGlow(p, size * 3.6f, starColor);
                // 真实航点始终有不透明星核和定位环，未访问星系也清晰可见。
                float radius = Mathf.Max(5, size * 0.78f);
                var core = new Rect(p.x - radius, p.y - radius, radius * 2, radius * 2);
                GUI.DrawTexture(core, _white, ScaleMode.StretchToFill, true, 0,
                    Color.Lerp(starColor, Color.white, 0.65f), 0, radius);
                DrawRing(p, radius * 4.6f, current ? Ice : starColor);

                if (focused || hovered)
                    DrawRing(p, size * (hovered ? 9.5f : 8.2f), new Color(0.8f, 0.94f, 1f, hovered ? 0.75f : 0.45f));
                if (current)
                {
                    float pulse = 1f + 0.04f * (float)System.Math.Sin(Time.unscaledTime * 2.4f);
                    DrawRing(p, size * 10.5f * pulse, new Color(0.46f, 0.88f, 1f, 0.88f));
                    DrawRing(p, size * 7.4f, Ice);
                }

                if (!chart.Contains(p)) continue;
                var nameStyle = current ? _nodeCurrentCenterStyle : visited ? _nodeNameCenterStyle : _nodeDimCenterStyle;
                string name = node.Name + (current ? " （当前）" : "");
                bool expanded = hovered || _mapZoom >= 1.45f;
                bool above = false;
                if (map.Missions != null)
                    foreach (var marker in map.Missions)
                        if (marker.TargetSystemId == node.SystemId && marker.MarkerOffsetY < 0) { above = true; break; }
                const float nameH = 26f;
                const float subH = 18f;
                float labelW = Mathf.Min(chart.width - 8, expanded ? 190f : current ? 150f : 116f);
                float labelX = Mathf.Clamp(p.x - labelW * 0.5f, chart.x + 4f, chart.x + chart.width - labelW - 4f);
                float labelY = above ? p.y - size * 1.4f - (expanded ? nameH + subH + 4f : nameH + 4f)
                    : p.y + size * 1.4f + 4f;
                Fill(new Rect(labelX + 14f, labelY, labelW - 28f, expanded ? nameH + subH : nameH),
                    new Color(0.02f, 0.03f, 0.06f, 0.54f));
                GUI.Label(new Rect(labelX, labelY, labelW, nameH), name, nameStyle);
                if (!expanded) continue;
                string sub = (string.IsNullOrEmpty(node.Threat) ? "" : "威胁 " + node.Threat) +
                    (visited ? "" : " · 未探明") +
                    (node.LocalBodies != null && node.LocalBodies.Length > 0 ? " · " + node.LocalBodies.Length + " 天体" : "");
                GUI.Label(new Rect(labelX, labelY + nameH, labelW, subH), sub, _smallCenterStyle);
            }
        }

        private static void StarClassStyle(string starClass, out Color color, out float size)
        {
            char c = string.IsNullOrEmpty(starClass) ? 'G' : char.ToUpperInvariant(starClass[0]);
            switch (c)
            {
                case 'O':
                case 'B':
                    color = new Color(0.62f, 0.78f, 1f, 1f); size = 10f; break;
                case 'A':
                    color = new Color(0.85f, 0.92f, 1f, 1f); size = 9f; break;
                case 'F':
                    color = new Color(1f, 0.97f, 0.88f, 1f); size = 8.4f; break;
                case 'G':
                    color = new Color(1f, 0.89f, 0.64f, 1f); size = 8f; break;
                case 'K':
                    color = new Color(1f, 0.72f, 0.42f, 1f); size = 7.5f; break;
                default:
                    color = new Color(1f, 0.50f, 0.36f, 1f); size = 7f; break;
            }
        }

        private void DrawMissionMarkers(StarMapSnapshot map, Rect chart, MapView view)
        {
            if (map.Missions == null) return;
            foreach (var mission in map.Missions)
            {
                var pos = MissionScreenPosition(map, mission, view);
                bool selected = mission.Key == _selectedKey;
                bool hovered = mission.Key == _hoverMissionKey;
                Color color = mission.Available
                    ? Gold : new Color(0.61f, 0.68f, 0.79f);
                float scale = selected ? 1.32f : hovered ? 1.18f : 1f;
                DrawGlow(pos, 40f * scale, new Color(color.r, color.g, color.b,
                    selected ? 0.5f : hovered ? 0.45f : 0.24f));
                if (selected || hovered)
                {
                    float pulse = selected ? 1f + 0.06f * (float)System.Math.Sin(Time.unscaledTime * 3.2f) : 1f;
                    DrawRing(pos, 32f * scale * pulse, new Color(color.r, color.g, color.b, selected ? 0.9f : 0.68f));
                }
                DrawDiamond(pos, 16f * scale, Color.Lerp(color, Color.white, selected ? 0.35f : 0f));
                Fill(new Rect(pos.x - 2f * scale, pos.y - 2f * scale, 4f * scale, 4f * scale),
                    new Color(0.04f, 0.06f, 0.11f, 1f));

                if ((selected || hovered) && chart.Contains(pos))
                {
                    string label = (mission.Available ? "" : "锁定 · ") + (mission.Title ?? mission.Key);
                    float labelW = Mathf.Min(chart.width - 8, 148f);
                    float lx = Mathf.Clamp(pos.x - labelW * 0.5f, chart.x + 4f, chart.x + chart.width - labelW - 4f);
                    float ly = Mathf.Clamp(pos.y + (mission.MarkerOffsetY < 0 ? 20 : -40), chart.y + 6, chart.yMax - 24);
                    Fill(new Rect(lx + 12f, ly, labelW - 24f, 18f), new Color(0.02f, 0.035f, 0.065f, 0.86f));
                    Fill(new Rect(lx + 12f, ly, 2f, 18f), color);
                    GUI.Label(new Rect(lx + 14, ly, labelW - 28, 18), label, _centerStyle);
                }
            }
        }

        private void DrawMapTooltip(StarMapSnapshot map, Rect chart, MapView view)
        {
            StarMapMissionView mission = null;
            if (!string.IsNullOrEmpty(_hoverMissionKey) && map.Missions != null)
                foreach (var m in map.Missions)
                    if (m.Key == _hoverMissionKey) { mission = m; break; }
            StarMapNodeView node = null;
            if (!string.IsNullOrEmpty(_hoverNodeId) && map.Nodes != null)
                foreach (var n in map.Nodes)
                    if (n.SystemId == _hoverNodeId) { node = n; break; }
            if (mission == null && node == null) return;

            bool hasNearStars = node != null && node.Lighting.Sources != null && node.Lighting.Sources.Count > 0;
            bool showLockHint = mission != null && !mission.Available && !string.IsNullOrEmpty(mission.LockHint);
            bool showRunCount = mission != null && mission.Available && mission.CompletionCount > 0;
            int rows;
            if (mission != null)
                rows = 6 + (showLockHint || showRunCount ? 1 : 0);
            else
                rows = 6 + (hasNearStars ? 2 : 0);

            // 单列窄表格：靠左居中显示，减少对星图的遮挡。
            float boxW = Mathf.Clamp(chart.width - BriefWidth(chart.width + 32) - 36f, 220f, 260f);
            const float pad = 12f;
            const float rowH = 20f;
            const float titleH = 22f;
            const float descH = 34f;
            float boxH = 10f + titleH + (mission == null ? 2f + descH + 4f : 4f) + rows * rowH + 8f;
            float boxY = chart.y + Mathf.Max(0f, (chart.height - boxH) * 0.5f);
            var box = new Rect(chart.x + 12f, boxY, boxW, boxH);
            Fill(box, new Color(0.018f, 0.03f, 0.058f, 0.94f));
            Fill(new Rect(box.x, box.y, 3f, box.height), _accentColor);

            float innerX = box.x + pad;
            float innerW = box.width - pad * 2f;
            float cursorY = box.y + 10f;
            GUI.Label(new Rect(innerX, cursorY, innerW, titleH),
                mission != null ? (mission.Title ?? mission.Key) : (node.Name ?? node.SystemId), _sectionStyle);
            cursorY += titleH;
            if (mission == null)
            {
                cursorY += 2f;
                GUI.Label(new Rect(innerX, cursorY, innerW, descH), node.Description ?? "", _tooltipBodyStyle);
                cursorY += descH + 4f;
            }
            else cursorY += 4f;

            float tableTop = cursorY;
            Fill(new Rect(box.x + 8f, tableTop, box.width - 16f, rows * rowH),
                new Color(0.04f, 0.055f, 0.09f, 0.92f));
            for (int r = 1; r < rows; r++)
                Fill(new Rect(innerX, tableTop + r * rowH, innerW, 1f), _lineColor);

            int row = 0;
            if (mission != null)
            {
                DrawTooltipRow(tableTop, rowH, row++, innerX, innerW,
                    "目标星系", NodeName(map, mission.TargetSystemId));
                DrawTooltipRow(tableTop, rowH, row++, innerX, innerW,
                    "任务类别", mission.Category);
                DrawTooltipRow(tableTop, rowH, row++, innerX, innerW,
                    "难度", mission.Difficulty);
                DrawTooltipRow(tableTop, rowH, row++, innerX, innerW,
                    "状态", mission.Available ? "可接取" : "锁定",
                    mission.Available ? _goodColor : _warnColor);
                DrawTooltipRow(tableTop, rowH, row++, innerX, innerW,
                    "任务目标", mission.Objective);
                DrawTooltipRow(tableTop, rowH, row++, innerX, innerW,
                    "任务奖励", mission.RewardHint);
                if (showLockHint)
                    DrawTooltipRow(tableTop, rowH, row++, innerX, innerW,
                        "锁定原因", mission.LockHint, _warnColor);
                else if (showRunCount)
                    DrawTooltipRow(tableTop, rowH, row++, innerX, innerW,
                        "执行记录", "已执行 " + mission.CompletionCount + " 次");
            }
            else
            {
                int starCount = node.Stars != null ? node.Stars.Length : 0;
                DrawTooltipRow(tableTop, rowH, row++, innerX, innerW,
                    "恒星数量", starCount + " 颗");
                DrawTooltipRow(tableTop, rowH, row++, innerX, innerW,
                    "威胁", string.IsNullOrEmpty(node.Threat) ? "未知" : node.Threat,
                    ThreatColor(node.Threat));
                DrawTooltipRow(tableTop, rowH, row++, innerX, innerW,
                    "星系形态", string.IsNullOrEmpty(node.Morphology) ? "未知" : node.Morphology);
                DrawTooltipRow(tableTop, rowH, row++, innerX, innerW,
                    "恒星类型", string.IsNullOrEmpty(node.StarClass) ? "未知" : node.StarClass);
                DrawTooltipRow(tableTop, rowH, row++, innerX, innerW,
                    "光照强度", node.Starlight01.ToString("0.00"));
                int localCount = node.LocalBodies != null ? node.LocalBodies.Length : 0;
                DrawTooltipRow(tableTop, rowH, row++, innerX, innerW,
                    "局部天体", localCount > 0 ? localCount + " 天体" : "无");
                if (hasNearStars)
                {
                    string names = "";
                    foreach (var star in node.Lighting.Sources)
                        names += (names.Length == 0 ? "" : " / ") + star.Name;
                    DrawTooltipRow(tableTop, rowH, row++, innerX, innerW, "近星", names);
                    DrawTooltipRow(tableTop, rowH, row++, innerX, innerW,
                        "辐照度", node.Lighting.IrradianceWm2.ToString("0") + " W/m²");
                }
            }
        }

        private void DrawTooltipRow(float tableTop, float rowH, int row, float x, float width,
            string label, string value, Color? tint = null)
        {
            DrawTooltipPair(new Rect(x, tableTop + row * rowH, width, rowH), label, value, tint);
        }

        private static Color ThreatColor(string threat)
        {
            if (string.IsNullOrEmpty(threat)) return new Color(0.72f, 0.78f, 0.86f, 1f);
            if (threat.IndexOf("高", System.StringComparison.Ordinal) >= 0)
                return new Color(1f, 0.40f, 0.36f, 1f);
            if (threat.IndexOf("中", System.StringComparison.Ordinal) >= 0)
                return new Color(0.96f, 0.76f, 0.32f, 1f);
            if (threat.IndexOf("低", System.StringComparison.Ordinal) >= 0 ||
                threat.IndexOf("安全", System.StringComparison.Ordinal) >= 0)
                return new Color(0.38f, 0.85f, 0.56f, 1f);
            return new Color(0.72f, 0.78f, 0.86f, 1f);
        }

        private void DrawTooltipPair(Rect cell, string label, string value, Color? tint = null)
        {
            const float labelW = 54f;
            GUI.Label(new Rect(cell.x, cell.y, labelW, cell.height), label, _tableLabelStyle);
            var valueRect = new Rect(cell.x + labelW, cell.y, Mathf.Max(0f, cell.width - labelW), cell.height);
            string text = string.IsNullOrEmpty(value) ? "—" : value;
            if (tint.HasValue)
            {
                Color previous = GUI.color;
                GUI.color = tint.Value;
                GUI.Label(valueRect, text, _tableTintStyle);
                GUI.color = previous;
            }
            else GUI.Label(valueRect, text, _tableValueStyle);
        }

        private void DrawMapFooter(StarMapSnapshot map, Rect chart, MapView basis)
        {
            float y = chart.yMax + 8;
            float end = chart.xMax;
            Fill(new Rect(chart.x, y, chart.width, 36), Glass);
            if (chart.width >= 560)
                GUI.Label(new Rect(chart.x + 12, y + 7, chart.width - 330, 22),
                    "◎ 当前舰队    ◆ 任务    滚轮缩放 · 拖动平移", _mapCaption);
            if (GUI.Button(new Rect(end - 74, y, 74, 36), "全景", _mapButton))
            {
                _mapZoom = 1;
                _mapFocusValid = false;
            }
            if (GUI.Button(new Rect(end - 166, y, 88, 36), "定位舰队", _mapButton))
            {
                int index = IndexOf(map, map.CurrentSystemId.ToString());
                if (index >= 0)
                {
                    var n = map.Nodes[index];
                    _mapZoom = Mathf.Max(2, _mapZoom);
                    _mapFocusX = basis.UseWorld ? n.WorldX : (n.X - 0.5f) * 100;
                    _mapFocusZ = basis.UseWorld ? n.WorldZ : (n.Y - 0.5f) * 100;
                    ClampMapFocus(basis, _mapZoom, ref _mapFocusX, ref _mapFocusZ);
                    _mapFocusValid = true;
                }
            }
            if (chart.width < 306) return;
            if (GUI.Button(new Rect(end - 206, y, 36, 36), "+", _mapButton))
                _mapZoom = Mathf.Min(MaxMapZoom, _mapZoom * 1.18f);
            if (GUI.Button(new Rect(end - 302, y, 36, 36), "−", _mapButton))
                _mapZoom = Mathf.Max(1, _mapZoom / 1.18f);
            GUI.Label(new Rect(end - 266, y, 60, 36), _mapZoom.ToString("0.0") + "x", _centerStyle);
            ClampMapFocus(basis, _mapZoom, ref _mapFocusX, ref _mapFocusZ);
        }

        private void RevealTarget(StarMapSnapshot map, StarMapMissionView mission, float w, float h)
        {
            if (mission == null) return;
            Rect chart = ChartBounds(w, h);
            MapView basis = ComputeBaseMapView(map, chart);
            var view = ApplyMapZoom(basis);
            var pos = MissionScreenPosition(map, mission, view);
            Rect visible = chart;
            visible.xMax = MissionBounds(w, h).x - 12;
            if (pos.x >= visible.x + 24 && pos.x <= visible.xMax - 24 &&
                pos.y >= chart.y + 40 && pos.y <= chart.yMax - 40) return;

            // 只平移镜头，保留用户的缩放级别。
            _mapFocusX = (view.MinX + view.MaxX) * 0.5f + (pos.x - visible.center.x) / view.Scale;
            _mapFocusZ = (view.MinZ + view.MaxZ) * 0.5f - (pos.y - chart.center.y) / view.Scale;
            ClampMapFocus(basis, _mapZoom, ref _mapFocusX, ref _mapFocusZ);
            _mapFocusValid = true;
        }

        private void DrawMissionPanel(StarMapSnapshot map, float w, float h)
        {
            if (_missionsCollapsed) return;
            Rect panel = MissionBounds(w, h);
            float width = panel.width;
            Fill(panel, Glass);
            Fill(new Rect(panel.x, panel.y, width, 1), _lineColor);
            Fill(new Rect(panel.x, panel.y, 62, 2), Ice);
            float x = panel.x + 14;
            float inner = width - 28;
            var selected = SelectedMission(map);
            GUI.Label(new Rect(x, panel.y + 10, inner, 26), "任务清单", _mapHeading);
            if (selected == null)
            {
                GUI.Label(new Rect(x, panel.y + 54, inner, 28), "暂无任务", _mapCaption);
                return;
            }
            int count = map.Missions.Length;
            int available = 0;
            foreach (var m in map.Missions) if (m.Available) available++;
            GUI.Label(new Rect(x, panel.y + 11, inner, 24), available + " / " + count + " 可接", _rightStyle);

            const float stride = 49;
            float listHeight = Mathf.Min(count * stride, Mathf.Max(stride, (panel.height - 100) * 0.42f));
            var list = new Rect(x, panel.y + 44, inner, listHeight);
            float rowWidth = inner - (listHeight < count * stride ? 20 : 0);
            if (_briefKey != selected.Key)
            {
                _briefScroll = Vector2.zero;
                _briefKey = selected.Key;
                float top = System.Array.IndexOf(map.Missions, selected) * stride;
                _missionScroll.y = Mathf.Clamp(_missionScroll.y, Mathf.Max(0, top + stride - listHeight), top);
            }
            _missionScroll = GUI.BeginScrollView(list, _missionScroll, new Rect(0, 0, rowWidth, count * stride));
            for (int i = 0; i < count; i++)
            {
                var m = map.Missions[i];
                bool active = m.Key == _selectedKey;
                var row = new Rect(0, i * stride, rowWidth, stride - 4);
                if (GUI.Button(row, GUIContent.none, active ? _cardSelectedStyle : m.Available ? _cardStyle : _cardLockedStyle))
                {
                    _selectedKey = m.Key;
                    RevealTarget(map, m, w, h);
                }
                Fill(new Rect(0, row.y, 3, row.height), active ? Ice : _lineColor);
                DrawDiamond(new Vector2(16, row.center.y), 9, m.Available ? Gold : Color.gray);
                GUI.Label(new Rect(30, row.y + 3, rowWidth - 110, 21), m.Title, _sectionStyle);
                GUI.Label(new Rect(rowWidth - 82, row.y + 3, 74, 20), "难度 " + m.Difficulty, _rightSmallStyle);
                GUI.Label(new Rect(30, row.y + 23, rowWidth - 38, 19), MissionStatusLine(m), _mapCaption);
            }
            GUI.EndScrollView();

            var action = new Rect(x, panel.yMax - 54, inner, 40);
            var detail = new Rect(x, list.yMax + 10, inner, Mathf.Max(1, action.y - list.yMax - 20));
            Fill(new Rect(x, list.yMax + 4, inner, 1), _lineColor);
            DrawMissionDetail(map, detail, selected);
            if (selected.Available)
            {
                if (GUI.Button(action, "开始任务  /  出发", _mapLaunch))
                    Controller.StartStarMapMission(selected.Key);
            }
            else
            {
                Fill(action, _panelAltColor);
                GUI.Label(action, "任务锁定", _centerStyle);
            }
        }

        private void DrawMissionDetail(StarMapSnapshot map, Rect area, StarMapMissionView mission)
        {
            // 按实际换行高度排版，出发按钮始终留在滚动区外。
            float width = area.width - 20;
            float y = 0;
            void Line(string text, GUIStyle style, float gap, bool draw)
            {
                if (string.IsNullOrEmpty(text)) return;
                var content = new GUIContent(text);
                float height = Mathf.Ceil(style.CalcHeight(content, width));
                if (draw) GUI.Label(new Rect(0, y, width, height), content, style);
                y += height + gap;
            }
            string requirement = RequirementLine(map, mission);
            if (!mission.Available && !string.IsNullOrEmpty(mission.LockHint))
                requirement = mission.LockHint + " · " + requirement;
            string location = mission.Category + "   /   " + NodeName(map, mission.TargetSystemId);
            string completed = mission.CompletionCount > 0 ? "已执行 " + mission.CompletionCount + " 次" : null;
            void Brief(bool draw)
            {
                y = 0;
                Line(mission.Title, _mapHeading, 2, draw);
                Line(location, _mapCaption, 10, draw);
                Line(Controller.StarMapMessage, _warnStyle, 6, draw);
                Line("任务目标", _mapCaption, 2, draw);
                Line(mission.Objective ?? "-", _mapText, 8, draw);
                Line("任务奖励", _mapCaption, 2, draw);
                Line(mission.RewardHint ?? "-", _mapText, 8, draw);
                Line("接取条件", _mapCaption, 2, draw);
                Line(requirement, _mapText, 6, draw);
                Line(completed, _mapCaption, 6, draw);
                Line("简报", _mapCaption, 2, draw);
                Line(mission.Summary ?? "-", _mapText, 4, draw);
            }
            Brief(false);
            _briefScroll = GUI.BeginScrollView(area, _briefScroll, new Rect(0, 0, width, y));
            Brief(true);
            GUI.EndScrollView();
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
            _glowTexture = BuildGlowTexture(64, false);
            _ringTexture = BuildGlowTexture(64, true);
            _diamondTexture = BuildDiamondTexture(32);

            Color bright = new Color(0.93f, 0.96f, 1f, 1f);
            Color muted = new Color(0.58f, 0.67f, 0.78f, 1f);
            Color faint = new Color(0.45f, 0.53f, 0.63f, 1f);

            _mapCaption = Clone(GUI.skin.label, 12, new Color(0.52f, 0.76f, 0.88f), TextAnchor.MiddleLeft, false);
            _mapCaption.clipping = TextClipping.Clip;
            _mapHeading = Clone(GUI.skin.label, 18, bright, TextAnchor.MiddleLeft, true);
            _mapHeading.clipping = TextClipping.Clip;
            _mapText = Clone(GUI.skin.label, 14, bright, TextAnchor.UpperLeft, true);
            _mapButton = Clone(GUI.skin.button, 13, bright, TextAnchor.MiddleCenter, false);
            _mapButton.normal.background = Solid(new Color(0.05f, 0.11f, 0.18f, 0.92f));
            _mapButton.hover.background = Solid(new Color(0.1f, 0.25f, 0.36f));
            _mapButton.active.background = _accent;
            _mapLaunch = Clone(GUI.skin.button, 15, Glass, TextAnchor.MiddleCenter, false);
            _mapLaunch.normal.background = Solid(Ice);
            _mapLaunch.hover.background = Solid(new Color(0.65f, 0.94f, 1f));
            _mapLaunch.active.background = _accent;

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

            _nodeCurrentStyle = Clone(GUI.skin.label, 11, _accentColor, TextAnchor.UpperLeft, false);
            _nodeDimStyle = Clone(GUI.skin.label, 11, faint, TextAnchor.UpperLeft, false);
            _nodeNameCenterStyle = Clone(GUI.skin.label, 13, bright, TextAnchor.UpperCenter, false);
            _nodeCurrentCenterStyle = Clone(GUI.skin.label, 13, Ice, TextAnchor.UpperCenter, false);
            _nodeDimCenterStyle = Clone(GUI.skin.label, 13, muted, TextAnchor.UpperCenter, false);
            _smallCenterStyle = Clone(GUI.skin.label, 10, faint, TextAnchor.UpperCenter, false);
            _tableLabelStyle = Clone(GUI.skin.label, 10, muted, TextAnchor.MiddleLeft, false);
            _tableLabelStyle.clipping = TextClipping.Clip;
            _tableValueStyle = Clone(GUI.skin.label, 11, bright, TextAnchor.MiddleLeft, false);
            _tableValueStyle.clipping = TextClipping.Clip;
            _tableTintStyle = Clone(GUI.skin.label, 11, Color.white, TextAnchor.MiddleLeft, false);
            _tableTintStyle.clipping = TextClipping.Clip;
            _tooltipBodyStyle = Clone(GUI.skin.label, 11, new Color(0.80f, 0.86f, 0.94f, 1f),
                TextAnchor.UpperLeft, true);
            _tooltipBodyStyle.clipping = TextClipping.Clip;
            _healthStyle = Clone(GUI.skin.label, 10, Color.white, TextAnchor.UpperLeft, false);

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

            _chipStyle = Clone(GUI.skin.button, 11, muted, TextAnchor.MiddleCenter, false);
            _chipStyle.normal.background = Solid(new Color(0.07f, 0.095f, 0.15f, 1f));
            _chipStyle.hover.background = Solid(new Color(0.11f, 0.16f, 0.24f, 1f));

            _chipSelectedStyle = Clone(GUI.skin.button, 11, bright, TextAnchor.MiddleCenter, false);
            _chipSelectedStyle.normal.background = Solid(new Color(0.10f, 0.25f, 0.35f, 1f));
            _chipSelectedStyle.hover.background = Solid(new Color(0.13f, 0.31f, 0.43f, 1f));
            _chipSelectedStyle.active.background = _accent;

            _cardTitleStyle = Clone(GUI.skin.label, 13, bright, TextAnchor.UpperLeft, false);
            _goodStyle = Clone(GUI.skin.label, 11, _goodColor, TextAnchor.MiddleLeft, false);
            _badgeStyle = Clone(GUI.skin.label, 10, new Color(0.03f, 0.06f, 0.10f, 1f),
                TextAnchor.MiddleCenter, false);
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

        private static Texture2D BuildGlowTexture(int size, bool ring)
        {
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            var pixels = new Color32[size * size];
            float half = (size - 1) * 0.5f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x - half) / half;
                    float dy = (y - half) / half;
                    float d = (float)System.Math.Sqrt(dx * dx + dy * dy);
                    float a;
                    if (ring)
                    {
                        float band = (d - 0.79f) / 0.085f;
                        a = (float)System.Math.Exp(-band * band);
                        a *= Mathf.Clamp01((1f - d) * 8f);
                    }
                    else
                    {
                        a = Mathf.Clamp01(1f - d);
                        a = a * a;
                    }
                    pixels[y * size + x] = new Color32(255, 255, 255,
                        (byte)Mathf.RoundToInt(Mathf.Clamp01(a) * 255f));
                }
            }
            texture.SetPixels32(pixels);
            texture.Apply();
            return texture;
        }

        private static Texture2D BuildDiamondTexture(int size)
        {
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            var pixels = new Color32[size * size];
            float half = (size - 1) * 0.5f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = Mathf.Abs((x - half) / half);
                    float dy = Mathf.Abs((y - half) / half);
                    float edge = dx + dy;
                    float a = Mathf.Clamp01((0.88f - edge) / 0.10f);
                    pixels[y * size + x] = new Color32(255, 255, 255,
                        (byte)Mathf.RoundToInt(Mathf.Clamp01(a) * 255f));
                }
            }
            texture.SetPixels32(pixels);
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

        private struct MapView
        {
            public Rect Chart;
            public bool UseWorld;
            public float MinX, MaxX, MinZ, MaxZ, Scale;
            public float WorldToX(float wx) => Chart.x + (wx - MinX) * Scale;
            public float WorldToY(float wz) => Chart.y + (MaxZ - wz) * Scale;
        }

        private static MapView ComputeBaseMapView(StarMapSnapshot map, Rect chart)
        {
            bool useWorld = false;
            if (map.Nodes != null)
                foreach (var node in map.Nodes)
                    if (node != null && (node.WorldX != 0f || node.WorldY != 0f || node.WorldZ != 0f))
                    { useWorld = true; break; }

            bool any = false;
            float minX = 0f, maxX = 0f, minZ = 0f, maxZ = 0f;
            if (map.Nodes != null)
            {
                foreach (var node in map.Nodes)
                {
                    if (node == null) continue;
                    float wx = useWorld ? node.WorldX : (node.X - 0.5f) * 100f;
                    float wz = useWorld ? node.WorldZ : (node.Y - 0.5f) * 100f;
                    if (!any) { minX = maxX = wx; minZ = maxZ = wz; any = true; }
                    else
                    {
                        minX = Mathf.Min(minX, wx); maxX = Mathf.Max(maxX, wx);
                        minZ = Mathf.Min(minZ, wz); maxZ = Mathf.Max(maxZ, wz);
                    }
                }
            }
            if (!any) { minX = -50f; maxX = 50f; minZ = -40f; maxZ = 40f; }

            float spanX = Mathf.Max(1f, maxX - minX);
            float spanZ = Mathf.Max(1f, maxZ - minZ);
            float pad = Mathf.Max(spanX, spanZ) * 0.21f + 8f;
            minX -= pad; maxX += pad; minZ -= pad; maxZ += pad;
            float worldW = maxX - minX;
            float worldH = maxZ - minZ;
            // 初始构图给右侧控件留白，但始终在完整视口上投影和拖动。
            float inset = Mathf.Min(chart.width * 0.48f, BriefWidth(chart.width + 32) + 12);
            float aspect = (chart.width - inset) / Mathf.Max(1f, chart.height);
            if (worldW / worldH < aspect) worldW = worldH * aspect;
            else worldH = worldW / aspect;
            float extra = worldW * inset / (chart.width - inset);
            worldW += extra;
            float cx = (minX + maxX + extra) * 0.5f;
            float cz = (minZ + maxZ) * 0.5f;
            float scale = chart.width / worldW;
            // 初始构图在左侧可视区内略向画面中心与垂直中线靠拢，给左侧悬停表格留出空间。
            float visibleCenterX = chart.x + (chart.width - inset) * 0.5f;
            float shiftX = (chart.x + chart.width * 0.5f - visibleCenterX) * 0.75f;
            float shiftUp = Mathf.Max(0f, chart.y + chart.height * 0.5f - Screen.height * 0.5f);
            float viewCenterX = cx - shiftX / scale;
            float viewCenterZ = cz + shiftUp / scale;
            float halfW = worldW * 0.5f;
            float halfH = worldH * 0.5f;
            return new MapView
            {
                Chart = chart,
                UseWorld = useWorld,
                MinX = viewCenterX - halfW,
                MaxX = viewCenterX + halfW,
                MinZ = viewCenterZ - halfH,
                MaxZ = viewCenterZ + halfH,
                Scale = scale
            };
        }

        private static Vector2 NodeScreen(StarMapNodeView node, MapView view)
        {
            float wx = view.UseWorld ? node.WorldX : (node.X - 0.5f) * 100f;
            float wz = view.UseWorld ? node.WorldZ : (node.Y - 0.5f) * 100f;
            return new Vector2(view.WorldToX(wx), view.WorldToY(wz));
        }

        private static Vector2 MissionScreenPosition(StarMapSnapshot map, StarMapMissionView mission, MapView view)
        {
            int index = IndexOf(map, mission.TargetSystemId);
            if (index < 0)
                return new Vector2(view.Chart.x + view.Chart.width * 0.5f,
                    view.Chart.y + view.Chart.height * 0.5f);
            var p = NodeScreen(map.Nodes[index], view);
            // 小窗口下也为恒星和任务保留独立的命中区域。
            var delta = new Vector2(mission.MarkerOffsetX * view.Chart.width,
                -mission.MarkerOffsetY * view.Chart.height);
            if (delta.sqrMagnitude > 0 && delta.sqrMagnitude < 32 * 32) delta = delta.normalized * 32;
            return p + delta;
        }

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

        private void DrawGlow(Vector2 center, float diameter, Color color)
        {
            if (_glowTexture == null) return;
            GUI.color = color;
            GUI.DrawTexture(new Rect(center.x - diameter * 0.5f, center.y - diameter * 0.5f, diameter, diameter), _glowTexture);
            GUI.color = Color.white;
        }

        private void DrawRing(Vector2 center, float diameter, Color color)
        {
            if (_ringTexture == null) return;
            GUI.color = color;
            GUI.DrawTexture(new Rect(center.x - diameter * 0.5f, center.y - diameter * 0.5f, diameter, diameter), _ringTexture);
            GUI.color = Color.white;
        }

        private void DrawDiamond(Vector2 center, float diameter, Color color)
        {
            if (_diamondTexture == null) return;
            GUI.color = color;
            GUI.DrawTexture(new Rect(center.x - diameter * 0.5f, center.y - diameter * 0.5f, diameter, diameter), _diamondTexture);
            GUI.color = Color.white;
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

        // 纯紫色云气，无随机星点。节点、轨道和任务图标全部由前景快照绘制。
        private static Texture2D BuildNebula(int seed)
        {
            const int width = 512, height = 288;
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            var pixels = new Color32[width * height];
            Color dark = new Color(0.025f, 0.015f, 0.068f);
            Color violet = new Color(0.26f, 0.105f, 0.42f);
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                float u = x / (float)width, v = y / (float)height;
                float warp = Fbm(seed, u * 3, v * 2, 4) - 0.5f;
                float cloud = Fbm(seed + 117, u * 6 + warp, v * 4 - warp, 5);
                float d = v - 0.54f + (u - 0.5f) * 0.56f + warp * 0.65f;
                float band = Mathf.Exp(-d * d * 14);
                pixels[y * width + x] = Color.Lerp(dark, violet, (0.15f + band) * cloud * cloud);
            }
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }

        private static float Fbm(int seed, float x, float y, int octaves)
        {
            float sum = 0f, amp = 0.5f, norm = 0f;
            for (int o = 0; o < octaves; o++)
            {
                sum += amp * ValueNoise(seed + o * 1013, x, y);
                norm += amp;
                x *= 2.03f;
                y *= 2.03f;
                amp *= 0.5f;
            }
            return norm > 0f ? sum / norm : 0f;
        }

        private static float ValueNoise(int seed, float x, float y)
        {
            int xi = (int)System.Math.Floor(x);
            int yi = (int)System.Math.Floor(y);
            float tx = x - xi, ty = y - yi;
            tx = tx * tx * (3f - 2f * tx);
            ty = ty * ty * (3f - 2f * ty);
            float a = Hash01(unchecked(seed ^ (xi * 374761393) ^ (yi * 668265263)));
            float b = Hash01(unchecked(seed ^ ((xi + 1) * 374761393) ^ (yi * 668265263)));
            float c = Hash01(unchecked(seed ^ (xi * 374761393) ^ ((yi + 1) * 668265263)));
            float d = Hash01(unchecked(seed ^ ((xi + 1) * 374761393) ^ ((yi + 1) * 668265263)));
            float top = a + (b - a) * tx;
            float bottom = c + (d - c) * tx;
            return top + (bottom - top) * ty;
        }

        private static float Hash01(int h)
        {
            unchecked
            {
                uint v = (uint)h;
                v ^= v >> 16;
                v *= 0x7feb352dU;
                v ^= v >> 15;
                v *= 0x846ca68bU;
                v ^= v >> 16;
                return (v & 0x00FFFFFF) / 16777215f;
            }
        }
    }
}
