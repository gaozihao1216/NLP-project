// 星图灰盒界面：顶部资源栏 + 左侧航线图 + 右侧任务清单与详情。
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
        private enum MainTab { StarMap, WeaponLibrary, SkillTree, Repair, Collection }

        public BattleSceneController Controller;

        private MainTab _tab = MainTab.StarMap;
        private StarPawn.Foundation.EntityId _selectedShip;
        private Vector2 _equipmentScroll;
        private Vector2 _equipmentUpgradeScroll;
        private string _selectedSkillNodeId;
        private StarPawn.Foundation.EntityId _selectedRepairShip;
        private Vector2 _repairScroll;
        private MiningMiniGame _mining;
        private float _lastMiningTime;
        private int _miningSeed = 20261218;
        private string _collectFeedback;
        private bool _miningAttackQueued;

        private string _selectedKey;
        private string _hoverMissionKey;
        private string _hoverNodeId;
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
        private string _galaxyTextureKey;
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
        private GUIStyle _nodeNameCenterStyle;
        private GUIStyle _nodeCurrentCenterStyle;
        private GUIStyle _nodeDimCenterStyle;
        private GUIStyle _smallCenterStyle;
        private GUIStyle _cardStyle;
        private GUIStyle _cardSelectedStyle;
        private GUIStyle _cardLockedStyle;
        private GUIStyle _primaryStyle;
        private GUIStyle _warnStyle;
        private GUIStyle _detailTitleStyle;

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

            GUI.Label(new Rect(24f, 10f, w * 0.48f, 30f), map.Title ?? "星图", _titleStyle);
            GUI.Label(new Rect(24f, 40f, w * 0.48f, 20f),
                (map.Subtitle ?? "") + "   ·   星图 " + (map.MapId ?? "-"), _subtitleStyle);

            string stats = "信用点 " + map.Credits + "    合金 " + map.Alloy + "    技能点 " + map.SkillPoints +
                "    军功 " + map.Merit + "    在编舰 " + map.FleetShips;
            GUI.Label(new Rect(w - 664f, 10f, 640f, 24f), stats, _rightStyle);
            GUI.Label(new Rect(w - 664f, 36f, 640f, 20f),
                "当前星系  " + NodeName(map, map.CurrentSystemId.ToString()), _rightSmallStyle);
        }

        // ---- 主界面页签切换 ----

        private void DrawTabs(float w)
        {
            float x = 20f, y = 72f, bw = 142f, bh = 30f, gap = 8f;
            if (GUI.Button(new Rect(x, y, bw, bh), "星图", _tab == MainTab.StarMap ? _cardSelectedStyle : _cardStyle))
                _tab = MainTab.StarMap;
            if (GUI.Button(new Rect(x + (bw + gap), y, bw, bh), "战舰升级", _tab == MainTab.WeaponLibrary ? _cardSelectedStyle : _cardStyle))
                _tab = MainTab.WeaponLibrary;
            if (GUI.Button(new Rect(x + (bw + gap) * 2f, y, bw, bh), "技能升级", _tab == MainTab.SkillTree ? _cardSelectedStyle : _cardStyle))
                _tab = MainTab.SkillTree;
            if (GUI.Button(new Rect(x + (bw + gap) * 3f, y, bw, bh), "战舰维修", _tab == MainTab.Repair ? _cardSelectedStyle : _cardStyle))
                _tab = MainTab.Repair;
            if (GUI.Button(new Rect(x + (bw + gap) * 4f, y, bw, bh), "资源采集", _tab == MainTab.Collection ? _cardSelectedStyle : _cardStyle))
                _tab = MainTab.Collection;
            GUI.Label(new Rect(x + (bw + gap) * 5f + 12f, y + 6f, w - x - (bw + gap) * 5f - 32f, 20f),
                "主界面 · 星图 / 战舰升级 / 技能升级 / 战舰维修 / 资源采集", _smallStyle);
        }

        // ---- 战舰升级页（武器库风格）----

        private void DrawEquipmentPage(float w, float h)
        {
            var view = Controller.Equipment;
            float leftW = Mathf.Max(440f, w * 0.42f);
            var left = new Rect(20f, ContentTop, leftW, h - ContentTop - 20f);
            Fill(left, _panelColor);
            Fill(new Rect(left.x, left.y, 3f, left.height), _accentColor);
            GUI.Label(new Rect(left.x + 18f, left.y + 12f, left.width - 36f, 26f), "武器库 · 战舰升级", _sectionStyle);
            GUI.Label(new Rect(left.x + 18f, left.y + 38f, left.width - 36f, 20f),
                view == null ? "信用点 —    合金 —    技能点 —" :
                    "信用点 " + view.Credits + "    合金 " + view.Alloy + "    技能点 " + view.SkillPoints, _labelStyle);

            if (view == null || view.Ships == null || view.Ships.Length == 0)
            {
                GUI.Label(new Rect(left.x + 18f, left.y + 68f, left.width - 36f, 40f),
                    "武器库中没有可升级的舰船。", _bodyStyle);
                return;
            }
            if (!HasShip(view, _selectedShip)) _selectedShip = view.Ships[0].ShipId;

            var list = new Rect(left.x + 12f, left.y + 66f, left.width - 24f, left.height - 80f);
            float rowW = list.width - 18f;
            float contentH = Mathf.Max(list.height, view.Ships.Length * 92f + 8f);
            _equipmentScroll = GUI.BeginScrollView(list, _equipmentScroll, new Rect(0f, 0f, rowW, contentH));
            float rowY = 0f;
            foreach (var ship in view.Ships)
            {
                if (ship == null) continue;
                var row = new Rect(0f, rowY, rowW, 84f);
                bool selected = _selectedShip.Equals(ship.ShipId);
                bool locked = ship.IsDestroyed || !ship.IsInFleet;
                var style = selected ? _cardSelectedStyle : locked ? _cardLockedStyle : _cardStyle;
                if (GUI.Button(row, "", style)) _selectedShip = ship.ShipId;

                Color tint = locked ? new Color(0.48f, 0.52f, 0.58f, 0.85f) : Color.white;
                var shipIcon = Controller.Icons.Ship(new ContentId(ship.DefinitionId),
                    ship.AssignedRole == SquadRole.Flagship, BattleIconStyle.Solid);
                DrawIcon(new Rect(row.x + 12f, row.y + 14f, 56f, 56f), shipIcon, tint);

                int leveled, total, currentLevels, maxLevels;
                EquipmentTotals(ship, out leveled, out total, out currentLevels, out maxLevels);
                string shipLabel = EquipmentShipName(ship);
                if (!string.IsNullOrEmpty(ship.ShipClass)) shipLabel += " · " + ship.ShipClass;
                GUI.Label(new Rect(row.x + 80f, row.y + 7f, row.width - 94f, 20f),
                    (selected ? "▶ " : "") + shipLabel, _labelStyle);
                GUI.Label(new Rect(row.x + 80f, row.y + 28f, row.width - 94f, 18f),
                    RepairRoleText(ship.AssignedRole) + " · 分队 " + (ship.SquadIndex + 1) +
                    " · " + ShipUpgradeStatusText(ship), _smallStyle);
                GUI.Label(new Rect(row.x + 80f, row.y + 47f, row.width - 94f, 18f),
                    "已强化 " + leveled + "/" + total + " 项 · 总等级 " + currentLevels + "/" + maxLevels, _smallStyle);
                var barBg = new Rect(row.x + 80f, row.y + 72f, row.width - 96f, 4f);
                Fill(barBg, new Color(0.03f, 0.045f, 0.075f, 1f));
                float progress = maxLevels > 0 ? Mathf.Clamp01(currentLevels / (float)maxLevels) : 0f;
                if (progress > 0f && !locked)
                    Fill(new Rect(barBg.x, barBg.y, barBg.width * progress, barBg.height), _accentColor);
                rowY += 92f;
            }
            GUI.EndScrollView();

            var right = new Rect(left.x + leftW + 20f, ContentTop,
                w - left.x - leftW - 40f, h - ContentTop - 20f);
            Fill(right, _panelColor);
            Fill(new Rect(right.x, right.y, 3f, right.height), _accentColor);

            var selectedShip = FindShip(view, _selectedShip);
            if (selectedShip == null) return;
            Color headerTint = selectedShip.IsDestroyed || !selectedShip.IsInFleet
                ? new Color(0.48f, 0.52f, 0.58f, 0.85f) : Color.white;
            var headerIcon = Controller.Icons.Ship(new ContentId(selectedShip.DefinitionId),
                selectedShip.AssignedRole == SquadRole.Flagship, BattleIconStyle.Solid);
            DrawIcon(new Rect(right.x + 18f, right.y + 12f, 62f, 62f), headerIcon, headerTint);
            GUI.Label(new Rect(right.x + 92f, right.y + 10f, right.width - 110f, 26f),
                "战舰升级 · " + EquipmentShipName(selectedShip), _sectionStyle);
            GUI.Label(new Rect(right.x + 92f, right.y + 36f, right.width - 110f, 18f),
                (string.IsNullOrEmpty(selectedShip.ShipClass) ? selectedShip.DefinitionId : selectedShip.ShipClass) +
                " · " + RepairRoleText(selectedShip.AssignedRole) + " · 分队 " + (selectedShip.SquadIndex + 1), _smallStyle);
            int upgraded, upgradeCount, levelSum, maxLevelSum;
            EquipmentTotals(selectedShip, out upgraded, out upgradeCount, out levelSum, out maxLevelSum);
            GUI.Label(new Rect(right.x + 92f, right.y + 54f, right.width - 110f, 18f),
                ShipUpgradeStatusText(selectedShip) + " · 已强化 " + upgraded + "/" + upgradeCount +
                " 项 · 总等级 " + levelSum + "/" + maxLevelSum, _smallStyle);

            float y = right.y + 84f;
            if (!string.IsNullOrEmpty(Controller.UpgradeMessage))
            {
                GUI.Label(new Rect(right.x + 18f, y, right.width - 36f, 20f), Controller.UpgradeMessage, _warnStyle);
                y += 24f;
            }
            GUI.Label(new Rect(right.x + 18f, y, right.width - 36f, 20f),
                "逐舰独立改装，升级消耗合金与信用点；已击毁舰船保留在武器库但不可升级/出击/维修。", _smallStyle);
            y += 26f;

            if (selectedShip.Upgrades == null || selectedShip.Upgrades.Length == 0)
            {
                GUI.Label(new Rect(right.x + 18f, y, right.width - 36f, 24f), "该舰没有可升级的改装项。", _bodyStyle);
                return;
            }

            var upgradeList = new Rect(right.x + 12f, y, right.width - 24f,
                Mathf.Max(80f, right.y + right.height - y - 12f));
            float upgradeW = upgradeList.width - 18f;
            float upgradeContentH = Mathf.Max(upgradeList.height, selectedShip.Upgrades.Length * 98f + 8f);
            _equipmentUpgradeScroll = GUI.BeginScrollView(upgradeList, _equipmentUpgradeScroll,
                new Rect(0f, 0f, upgradeW, upgradeContentH));
            float upgradeY = 0f;
            foreach (var row in selectedShip.Upgrades)
            {
                if (row == null) continue;
                var card = new Rect(0f, upgradeY, upgradeW, 92f);
                Fill(card, _panelAltColor);
                bool can = row.CanUpgrade && !selectedShip.IsDestroyed && selectedShip.IsInFleet;
                string effectKey = string.IsNullOrEmpty(row.Effect) ? row.DimensionId : row.Effect;
                var icon = Controller.Icons.Resolve(row.IconId, UpgradeFallbackIcon(effectKey), BattleIconStyle.Solid);
                DrawIcon(new Rect(card.x + 12f, card.y + 20f, 48f, 48f), icon,
                    can || row.Level > 0 ? Color.white : new Color(0.5f, 0.54f, 0.6f, 0.85f));
                GUI.Label(new Rect(card.x + 72f, card.y + 8f, card.width - 250f, 20f),
                    row.Name + "   Lv " + row.Level + " / " + row.MaxLevel, _labelStyle);
                GUI.Label(new Rect(card.x + 72f, card.y + 28f, card.width - 250f, 18f),
                    row.Description ?? string.Empty, _smallStyle);
                GUI.Label(new Rect(card.x + 72f, card.y + 46f, card.width - 250f, 18f),
                    "效果：每级 " + UpgradeEffectLabel(row) + "（当前累计 " +
                    UpgradeEffectLabel(row, row.Level * row.PercentPerLevel) + "）", _smallStyle);
                string costText = row.NextCost != null
                    ? "下一级：合金 " + row.NextCost.Alloy + " · 信用点 " + row.NextCost.Credits
                    : "已达最高等级";
                GUI.Label(new Rect(card.x + 72f, card.y + 64f, card.width - 250f, 18f), costText, _smallStyle);

                var button = new Rect(card.width - 186f, card.y + 29f, 174f, 34f);
                if (can)
                {
                    if (GUI.Button(button, "升级", _primaryStyle))
                        Controller.UpgradeEquipment(_selectedShip, row.DimensionId);
                }
                else
                {
                    Fill(button, new Color(0.14f, 0.15f, 0.18f, 1f));
                    string reason = selectedShip.IsDestroyed ? "已击毁，无法升级" :
                        !selectedShip.IsInFleet ? "不在舰队中" :
                        string.IsNullOrEmpty(row.Reason) ? "不可升级" : row.Reason;
                    GUI.Label(button, reason, _centerStyle);
                }
                upgradeY += 98f;
            }
            GUI.EndScrollView();
        }

        private static string ShipUpgradeStatusText(ShipUpgradeView ship)
        {
            if (ship == null) return "未知";
            if (ship.IsDestroyed) return "已击毁（保留，不可出击/升级/维修）";
            if (!ship.IsInFleet) return "不在编";
            if (ship.HullIntegrity01 >= 0.999f) return "战备就绪";
            return "受损 " + Mathf.RoundToInt(Mathf.Clamp01(ship.HullIntegrity01) * 100f) + "%";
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
                "    每场战斗结算固定 +1    点击左侧技能图标查看技能卡片并学习；所有增益对全舰队生效",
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
            float iconSize = Mathf.Clamp(Mathf.Min(sizeByW, sizeByH), 46f, 76f);
            float maxColGap = columns > 1
                ? (treeW - padX * 2f - columns * iconSize) / (columns - 1) : 0f;
            float colGap = Mathf.Clamp(Mathf.Min(230f, maxColGap), 44f, 230f);
            float totalW = columns * iconSize + (columns - 1) * colGap;
            float rowGap = rowCount > 1
                ? (canvasH - padY * 2f - iconSize) / (rowCount - 1) : 0f;
            rowGap = Mathf.Clamp(rowGap, 54f, 150f);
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

            bool selectedLearned = selectedNode.Level > 0;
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
                (string.IsNullOrEmpty(selectedNode.Branch) ? "技能" : selectedNode.Branch) + "分支 · 第 " +
                (selectedNode.Depth + 1) + " 层 · 一次性", _smallStyle);
            Fill(new Rect(cardRect.x + 20f, cardRect.y + 84f, cardRect.width - 40f, 1f),
                new Color(0.2f, 0.3f, 0.4f, 0.7f));
            GUI.Label(new Rect(cardRect.x + 20f, cardRect.y + 98f, cardRect.width - 40f, 84f),
                string.IsNullOrEmpty(selectedNode.Description) ? string.Empty : selectedNode.Description, _bodyStyle);
            GUI.Label(new Rect(cardRect.x + 20f, cardRect.y + 190f, cardRect.width - 40f, 20f),
                "效果：" + (string.IsNullOrEmpty(selectedNode.EffectText) ? "—" : selectedNode.EffectText), _labelStyle);

            float statusY = cardRect.y + 224f;
            if (selectedLearned)
            {
                GUI.Label(new Rect(cardRect.x + 20f, statusY, cardRect.width - 40f, 20f),
                    "状态：已学习（对所有舰船生效）", _labelStyle);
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
                    "学习消耗 " + selectedNode.NextCost + " 技能点（当前 " + tree.SkillPoints + "）", _labelStyle);
            }
            if (!string.IsNullOrEmpty(Controller.SkillMessage))
                GUI.Label(new Rect(cardRect.x + 20f, statusY + 58f, cardRect.width - 40f, 20f),
                    Controller.SkillMessage, _warnStyle);

            var learnButton = new Rect(cardRect.x + 20f, cardRect.y + cardRect.height - 48f,
                cardRect.width - 40f, 34f);
            if (selectedLearned)
            {
                Fill(learnButton, new Color(0.10f, 0.17f, 0.15f, 1f));
                GUI.Label(learnButton, "已学习", _centerStyle);
            }
            else if (selectedNode.CanUpgrade)
            {
                if (GUI.Button(learnButton, "学习（消耗 " + selectedNode.NextCost + " 技能点）", _primaryStyle))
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
                default: return _accentColor;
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
                    "\n   " + repairClass + " · 分队 " + (ship.SquadIndex + 1) +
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

        private void DrawMapPanel(StarMapSnapshot map, float w, float h)
        {
            float margin = 20f;
            float top = ContentTop;
            float leftW = MapPanelWidth(w);
            var panel = new Rect(margin, top, leftW, h - top - margin);
            Fill(panel, new Color(0.022f, 0.035f, 0.065f, 1f));
            Fill(new Rect(panel.x, panel.y, panel.width, 1f), new Color(0.28f, 0.48f, 0.66f, 0.55f));
            Fill(new Rect(panel.x, panel.y + panel.height - 1f, panel.width, 1f), new Color(0.12f, 0.22f, 0.34f, 0.8f));
            Fill(new Rect(panel.x, panel.y, 3f, panel.height), _accentColor);

            float footerH = 42f;
            var chart = new Rect(panel.x + 14f, panel.y + 58f, panel.width - 28f, panel.height - 58f - footerH - 4f);
            var baseView = ComputeBaseMapView(map, chart);
            ResetMapViewIfNeeded(map, chart, baseView);
            HandleMapZoom(chart, baseView);
            var view = ApplyMapZoom(baseView);
            EnsureGalaxyTexture(map, chart, baseView);

            GUI.Label(new Rect(panel.x + 18f, panel.y + 9f, panel.width - 36f, 26f), "星区星图投影", _sectionStyle);
            GUI.Label(new Rect(panel.x + 18f, panel.y + 34f, panel.width - 36f, 18f),
                "全局 Y 轴投影 · X/Z 世界平面 · " + (map.Nodes != null ? map.Nodes.Length : 0) +
                " 个恒星系 · 点击标记选择任务 · 滚轮缩放 " + _mapZoom.ToString("0.0") + "x · 拖动平移", _smallStyle);

            Fill(chart, new Color(0.008f, 0.013f, 0.03f, 1f));
            HandleMapInput(map, chart, baseView, view);
            // 输入在 MouseDown / MouseDrag / MouseUp / ScrollWheel 阶段处理，其余事件等待 Repaint 绘制。
            if (Event.current != null && Event.current.type != EventType.Repaint) return;

            if (_galaxyTexture != null)
            {
                float bw = Mathf.Max(0.001f, baseView.MaxX - baseView.MinX);
                float bh = Mathf.Max(0.001f, baseView.MaxZ - baseView.MinZ);
                float u0 = Mathf.Clamp01((view.MinX - baseView.MinX) / bw);
                float v0 = Mathf.Clamp01((view.MinZ - baseView.MinZ) / bh);
                float u1 = Mathf.Clamp01((view.MaxX - baseView.MinX) / bw);
                float v1 = Mathf.Clamp01((view.MaxZ - baseView.MinZ) / bh);
                GUI.color = Color.white;
                GUI.DrawTextureWithTexCoords(chart, _galaxyTexture, new Rect(u0, v0, u1 - u0, v1 - v0));
            }
            // 地图内容统一裁剪在 chart 内：后续图层放在以 chart 为原点的 Group 中，
            // 坐标使用局部 chart/view，避免缩放平移后光晕、连线、节点与标签溢出边框。
            GUI.BeginGroup(chart);
            var localChart = new Rect(0f, 0f, chart.width, chart.height);
            var localView = view;
            localView.Chart = localChart;
            DrawMapVignette(localChart);
            DrawMapFrame(localChart);
            DrawMapGrid(map, localChart, localView);
            DrawRoutes(map, localChart, localView);
            DrawLocalClusters(map, localChart, localView);
            DrawNodes(map, localChart, localView);
            DrawMissionMarkers(map, localChart, localView);
            DrawMapTooltip(map, localChart, localView);
            GUI.EndGroup();
            DrawMapFooter(map, panel, footerH);
        }

        private static float MapPanelWidth(float w)
        {
            float left = Mathf.Min(w * 0.64f, w - 440f);
            return Mathf.Max(420f, left);
        }

        private void EnsureGalaxyTexture(StarMapSnapshot map, Rect chart, MapView baseView)
        {
            int tw = Mathf.Clamp(Mathf.RoundToInt(chart.width * 1.15f), 400, 1150);
            int th = Mathf.Clamp(Mathf.RoundToInt(tw * chart.height / Mathf.Max(1f, chart.width)), 240, 760);
            string key = (map.MapId ?? "") + "|" + map.WorldSeed + "|" + map.WorldStarCount + "|" + tw + "x" + th + "|";
            if (map.Nodes != null)
                foreach (var node in map.Nodes)
                    key += node.SystemId + ":" + node.WorldX.ToString("0.0") + "," + node.WorldZ.ToString("0.0") + ";";
            if (map.Missions != null)
                foreach (var mission in map.Missions)
                    key += mission.TargetSystemId + ":" + mission.Key + ";";
            if (_galaxyTexture != null && _galaxyTextureKey == key) return;
            if (_galaxyTexture != null) UnityEngine.Object.Destroy(_galaxyTexture);
            _galaxyTexture = BuildGalaxyTexture(map, baseView, tw, th);
            _galaxyTextureKey = key;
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

            float oldZoom = Mathf.Clamp(_mapZoom, 1f, 3.2f);
            // 滚轮方向：向下滚放大，向上滚缩小。
            float factor = delta > 0f ? 1f / 1.18f : 1.18f;
            float newZoom = Mathf.Clamp(oldZoom * factor, 1f, 3.2f);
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
            float zoom = Mathf.Clamp(_mapZoom, 1f, 3.2f);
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
            if (pick != null) _selectedKey = pick.Key;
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
            Color edge = new Color(0.24f, 0.42f, 0.62f, 0.55f);
            Fill(new Rect(chart.x, chart.y, chart.width, 1f), edge);
            Fill(new Rect(chart.x, chart.y + chart.height - 1f, chart.width, 1f), edge);
            Fill(new Rect(chart.x, chart.y, 1f, chart.height), edge);
            Fill(new Rect(chart.x + chart.width - 1f, chart.y, 1f, chart.height), edge);
            Color tick = new Color(0.56f, 0.82f, 1f, 0.8f);
            float l = 12f;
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
            GUI.Label(new Rect(chart.x + 10f, chart.y + 8f, 260f, 16f),
                "X " + view.MinX.ToString("0") + " … " + view.MaxX.ToString("0") +
                "   Z " + view.MinZ.ToString("0") + " … " + view.MaxZ.ToString("0"), _smallStyle);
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
                    if (index <= i) continue;
                    var other = map.Nodes[index];
                    var p2 = NodeScreen(other, view);
                    bool highlight = !string.IsNullOrEmpty(selectedTarget) &&
                        (node.SystemId == selectedTarget || other.SystemId == selectedTarget);
                    Color color = highlight
                        ? new Color(0.56f, 0.86f, 1f, 0.72f)
                        : new Color(0.34f, 0.56f, 0.78f, 0.32f);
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
            int steps = Mathf.Clamp(Mathf.RoundToInt(len / 7f), 12, 64);
            for (int i = 0; i <= steps; i++)
            {
                float t = i / (float)steps;
                float u = 1f - t;
                float x = u * u * a.x + 2f * u * t * cx + t * t * b.x;
                float y = u * u * a.y + 2f * u * t * cy + t * t * b.y;
                Fill(new Rect(x - 1.5f, y - 1.5f, 3f, 3f), color);
            }
            float pt = (Time.time * 0.11f + pulseOffset) % 1f;
            if (pt < 0f) pt += 1f;
            float pu = 1f - pt;
            float px = pu * pu * a.x + 2f * pu * pt * cx + pt * pt * b.x;
            float py = pu * pu * a.y + 2f * pu * pt * cy + pt * pt * b.y;
            Fill(new Rect(px - 2f, py - 2f, 4f, 4f), new Color(color.r, color.g, color.b, 0.85f));
        }

        private void DrawLocalClusters(StarMapSnapshot map, Rect chart, MapView view)
        {
            if (map.Nodes == null) return;
            var selected = SelectedMission(map);
            string selectedTarget = selected != null ? selected.TargetSystemId : null;
            foreach (var node in map.Nodes)
            {
                if (node.LocalBodies == null || node.LocalBodies.Length == 0) continue;
                var center = NodeScreen(node, view);
                bool focused = node.SystemId == selectedTarget || node.SystemId == _hoverNodeId || node.IsCurrent;
                float clusterR = focused ? 31f : 25f;
                Color ringTint = focused
                    ? new Color(0.6f, 0.86f, 1f, 0.34f)
                    : new Color(0.45f, 0.62f, 0.8f, 0.14f);
                DrawRing(center, clusterR * 2.7f, ringTint);
                for (int i = 0; i < node.LocalBodies.Length; i++)
                {
                    var body = node.LocalBodies[i];
                    float bx = center.x + body.OffsetX * clusterR;
                    float by = center.y - body.OffsetZ * clusterR;
                    float size = Mathf.Clamp(body.Radius01 * 24f, 1.8f, 4.2f);
                    Color bodyColor = LocalBodyColor(i);
                    DrawGlow(new Vector2(bx, by), size * 4.2f, new Color(bodyColor.r, bodyColor.g, bodyColor.b, 0.30f));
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

                float dim = visited ? 1f : 0.62f;
                Color glow = new Color(starColor.r, starColor.g, starColor.b,
                    0.18f * dim * (focused || hovered ? 1.8f : 1f));
                DrawGlow(p, size * 10f, glow);
                DrawGlow(p, size * 4.8f, new Color(starColor.r, starColor.g, starColor.b, 0.62f * dim));
                DrawGlow(p, size * 2.4f, Color.Lerp(starColor, Color.white, 0.62f));

                if (focused || hovered)
                    DrawRing(p, size * (hovered ? 9.5f : 8.2f), new Color(0.8f, 0.94f, 1f, hovered ? 0.75f : 0.45f));
                if (current)
                {
                    float pulse = 1f + 0.04f * (float)System.Math.Sin(Time.time * 2.4f);
                    DrawRing(p, size * 10.5f * pulse, new Color(0.46f, 0.88f, 1f, 0.88f));
                    DrawDiamond(new Vector2(p.x, p.y - size * 7f - 8f), 9f, new Color(0.52f, 0.92f, 1f, 0.95f));
                }

                var nameStyle = current ? _nodeCurrentCenterStyle : visited ? _nodeNameCenterStyle : _nodeDimCenterStyle;
                string name = node.Name + (current ? " （当前）" : "");
                float labelW = 190f;
                float labelX = Mathf.Clamp(p.x - labelW * 0.5f, chart.x + 4f, chart.x + chart.width - labelW - 4f);
                float labelY = p.y + size * 1.4f + 4f;
                Fill(new Rect(labelX + 14f, labelY, labelW - 28f, 34f), new Color(0.02f, 0.03f, 0.06f, 0.42f));
                GUI.Label(new Rect(labelX, labelY - 1f, labelW, 18f), name, nameStyle);
                string sub = (string.IsNullOrEmpty(node.Threat) ? "" : "威胁 " + node.Threat) +
                    (visited ? "" : " · 未探明") +
                    (node.LocalBodies != null && node.LocalBodies.Length > 0 ? " · 副本 " + node.LocalBodies.Length + " 天体" : "");
                GUI.Label(new Rect(labelX, labelY + 14f, labelW, 16f), sub, _smallCenterStyle);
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
                    ? new Color(0.5f, 0.95f, 0.64f, 1f)
                    : new Color(0.95f, 0.68f, 0.38f, 1f);
                float scale = selected ? 1.32f : hovered ? 1.18f : 1f;
                DrawGlow(pos, 40f * scale, new Color(color.r, color.g, color.b,
                    selected ? 0.5f : hovered ? 0.45f : 0.24f));
                if (selected || hovered)
                {
                    float pulse = selected ? 1f + 0.06f * (float)System.Math.Sin(Time.time * 3.2f) : 1f;
                    DrawRing(pos, 32f * scale * pulse, new Color(color.r, color.g, color.b, selected ? 0.9f : 0.68f));
                }
                DrawDiamond(pos, 16f * scale, Color.Lerp(color, Color.white, selected ? 0.35f : 0f));
                Fill(new Rect(pos.x - 2f * scale, pos.y - 2f * scale, 4f * scale, 4f * scale),
                    new Color(0.04f, 0.06f, 0.11f, 1f));

                if (selected || hovered)
                {
                    string label = mission.Title ?? mission.Key;
                    float labelW = 180f;
                    float lx = Mathf.Clamp(pos.x - labelW * 0.5f, chart.x + 4f, chart.x + chart.width - labelW - 4f);
                    float ly = Mathf.Clamp(pos.y - 38f, chart.y + 6f, chart.y + chart.height - 44f);
                    Fill(new Rect(lx + 12f, ly, labelW - 24f, 18f), new Color(0.02f, 0.035f, 0.065f, 0.86f));
                    Fill(new Rect(lx + 12f, ly, 2f, 18f), color);
                    GUI.Label(new Rect(lx, ly + 1f, labelW, 17f), label, _smallCenterStyle);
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

            float boxW = Mathf.Min(390f, chart.width - 24f);
            float boxH = mission != null ? 88f : 104f;
            var box = new Rect(chart.x + 12f, chart.y + chart.height - boxH - 10f, boxW, boxH);
            Fill(box, new Color(0.018f, 0.03f, 0.058f, 0.92f));
            Fill(new Rect(box.x, box.y, 3f, box.height), _accentColor);
            if (mission != null)
            {
                GUI.Label(new Rect(box.x + 14f, box.y + 8f, box.width - 28f, 20f),
                    mission.Title + "  [" + mission.Category + " / 难度 " + mission.Difficulty + "]", _nodeNameStyle);
                GUI.Label(new Rect(box.x + 14f, box.y + 30f, box.width - 28f, 18f),
                    (mission.Available ? "可接取" : "锁定") + " · 目标 " + NodeName(map, mission.TargetSystemId) +
                    " · " + MissionStatusLine(mission), _smallStyle);
                GUI.Label(new Rect(box.x + 14f, box.y + 50f, box.width - 28f, 34f),
                    "目标：" + (mission.Objective ?? "-") + "    奖励：" + (mission.RewardHint ?? "-"), _bodyStyle);
            }
            else
            {
                GUI.Label(new Rect(box.x + 14f, box.y + 8f, box.width - 28f, 20f),
                    node.Name + "  ·  威胁 " + (node.Threat ?? "-"), _nodeNameStyle);
                GUI.Label(new Rect(box.x + 14f, box.y + 28f, box.width - 28f, 40f),
                    node.Description ?? "", _bodyStyle);
                string local = node.LocalBodies != null && node.LocalBodies.Length > 0
                    ? "局部副本 " + node.LocalBodies.Length + " 天体 · " +
                      (string.IsNullOrEmpty(node.BattlefieldId) ? "固定地图" : node.BattlefieldId)
                    : "无局部副本快照";
                GUI.Label(new Rect(box.x + 14f, box.y + 72f, box.width - 28f, 18f),
                    "恒星类型 " + (node.StarClass ?? "-") + " · 光照 " + node.Starlight01.ToString("0.00") + " · " + local,
                    _smallStyle);
            }
        }

        private void DrawMapFooter(StarMapSnapshot map, Rect panel, float footerH)
        {
            var footer = new Rect(panel.x + 16f, panel.y + panel.height - footerH + 6f,
                panel.width - 32f, footerH - 12f);
            GUI.Label(new Rect(footer.x, footer.y, footer.width * 0.62f, 18f),
                "● 恒星系    ◆ 任务    ─ 航道    ◎ 当前所在    · 副本局部星群", _smallStyle);
            GUI.Label(new Rect(footer.x + footer.width * 0.58f, footer.y, footer.width * 0.42f, 18f),
                "Y 轴投影 · " + map.WorldStarCount + " 星点 · seed " + map.WorldSeed, _rightSmallStyle);
        }

        // ---- 右侧任务清单与详情 ----

        private void DrawMissionPanel(StarMapSnapshot map, float w, float h)
        {
            float leftW = MapPanelWidth(w);
            float x = 20f + leftW + 16f;
            var panel = new Rect(x, ContentTop, w - x - 20f, h - ContentTop - 20f);
            Fill(panel, _panelColor);
            Fill(new Rect(panel.x, panel.y, panel.width, 1f), new Color(0.28f, 0.48f, 0.66f, 0.55f));
            Fill(new Rect(panel.x, panel.y, 3f, panel.height), _accentColor);

            var selected = SelectedMission(map);
            int available = 0;
            if (map.Missions != null)
                foreach (var mission in map.Missions) if (mission.Available) available++;

            GUI.Label(new Rect(panel.x + 18f, panel.y + 12f, panel.width - 36f, 26f),
                "任务清单   " + available + " / " + (map.Missions != null ? map.Missions.Length : 0) + " 可接", _sectionStyle);
            GUI.Label(new Rect(panel.x + 18f, panel.y + 32f, panel.width - 36f, 16f),
                "点击星图任务标记或右侧卡片选择", _smallStyle);

            float y = panel.y + 56f;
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
            _glowTexture = BuildGlowTexture(64, false);
            _ringTexture = BuildGlowTexture(64, true);
            _diamondTexture = BuildDiamondTexture(32);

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
            _nodeNameCenterStyle = Clone(GUI.skin.label, 11, bright, TextAnchor.UpperCenter, false);
            _nodeCurrentCenterStyle = Clone(GUI.skin.label, 11, _accentColor, TextAnchor.UpperCenter, false);
            _nodeDimCenterStyle = Clone(GUI.skin.label, 11, faint, TextAnchor.UpperCenter, false);
            _smallCenterStyle = Clone(GUI.skin.label, 10, faint, TextAnchor.UpperCenter, false);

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
            float pad = Mathf.Max(spanX, spanZ) * 0.32f + 8f;
            minX -= pad; maxX += pad; minZ -= pad; maxZ += pad;
            float worldW = maxX - minX;
            float worldH = maxZ - minZ;
            float aspect = chart.width / Mathf.Max(1f, chart.height);
            if (worldW / worldH < aspect) worldW = worldH * aspect;
            else worldH = worldW / aspect;
            float cx = (minX + maxX) * 0.5f;
            float cz = (minZ + maxZ) * 0.5f;
            return new MapView
            {
                Chart = chart,
                UseWorld = useWorld,
                MinX = cx - worldW * 0.5f,
                MaxX = cx + worldW * 0.5f,
                MinZ = cz - worldH * 0.5f,
                MaxZ = cz + worldH * 0.5f,
                Scale = chart.width / worldW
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
            return new Vector2(p.x + mission.MarkerOffsetX * view.Chart.width,
                p.y - mission.MarkerOffsetY * view.Chart.height);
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

        // ---- 世界星图快照烘焙（固定种子，一次性生成，不随帧变化） ----

        private static Texture2D BuildGalaxyTexture(StarMapSnapshot map, MapView view, int width, int height)
        {
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false);
            int count = width * height;
            var r = new float[count];
            var g = new float[count];
            var b = new float[count];
            int seed = map.WorldSeed;
            float spanX = Mathf.Max(1f, view.MaxX - view.MinX);
            float spanZ = Mathf.Max(1f, view.MaxZ - view.MinZ);
            float centerX = (view.MinX + view.MaxX) * 0.5f;
            float centerZ = (view.MinZ + view.MaxZ) * 0.5f;

            for (int y = 0; y < height; y++)
            {
                float v = y / (float)Mathf.Max(1, height - 1);
                for (int x = 0; x < width; x++)
                {
                    float u = x / (float)Mathf.Max(1, width - 1);
                    float n1 = Fbm(seed, u * 2.6f, v * 2.6f, 4);
                    float n2 = Fbm(seed + 117, u * 5.2f + 3.1f, v * 5.2f + 1.7f, 3);
                    float n3 = Fbm(seed + 931, u * 1.4f + 9.2f, v * 1.4f + 4.4f, 2);
                    float bandDist = (float)System.Math.Abs((v - 0.56f) + (u - 0.5f) * 0.33f);
                    float band = (float)System.Math.Exp(-bandDist * bandDist * 16f);
                    float cloud = Mathf.Clamp01(n1 * 0.62f + n2 * 0.22f + n3 * 0.16f);
                    float glow = cloud * cloud * (0.35f + band * 0.65f);
                    float haze = Mathf.Clamp01(n2 - 0.35f) * band;
                    float dust = Fbm(seed + 409, u * 3.8f + 5.5f, v * 3.8f + 2.2f, 3);
                    dust = Mathf.Clamp01((dust - 0.48f) * 3.2f) * (0.35f + band * 0.65f);
                    float grain = (Hash01(seed + x * 131 + y * 977) - 0.5f) * 0.012f;
                    int idx = y * width + x;
                    r[idx] = 0.006f + 0.010f * (1f - v) + glow * 0.047f + haze * 0.082f + n3 * 0.010f - dust * 0.020f + grain;
                    g[idx] = 0.011f + 0.016f * (1f - v) + glow * 0.038f + haze * 0.028f + n3 * 0.016f - dust * 0.022f + grain;
                    b[idx] = 0.030f + 0.032f * (1f - v) + glow * 0.068f + haze * 0.045f + n3 * 0.050f - dust * 0.028f + grain;

                    float core = (float)System.Math.Exp(
                        -((u - 0.54f) * (u - 0.54f) * 12f + (v - 0.52f) * (v - 0.52f) * 12f));
                    r[idx] += core * 0.035f;
                    g[idx] += core * 0.026f;
                    b[idx] += core * 0.014f;

                    float vx = (u - 0.5f) * 2f, vy = (v - 0.5f) * 2f;
                    float vig = 1f - Mathf.Clamp01((vx * vx + vy * vy) * 0.42f);
                    r[idx] *= vig; g[idx] *= vig; b[idx] *= vig;
                }
            }

            // 任务目标星系作为视觉焦点：星点优先围绕任务点分布，离任务点越远越暗。
            var focus = new List<Vector2>();
            if (map.Missions != null && map.Nodes != null)
            {
                foreach (var mission in map.Missions)
                {
                    int index = IndexOf(map, mission.TargetSystemId);
                    if (index < 0) continue;
                    var node = map.Nodes[index];
                    if (node == null) continue;
                    float fx = view.UseWorld ? node.WorldX : (node.X - 0.5f) * 100f;
                    float fz = view.UseWorld ? node.WorldZ : (node.Y - 0.5f) * 100f;
                    bool duplicate = false;
                    for (int f = 0; f < focus.Count; f++)
                        if (Mathf.Abs(focus[f].x - fx) < 0.01f && Mathf.Abs(focus[f].y - fz) < 0.01f)
                        { duplicate = true; break; }
                    if (!duplicate) focus.Add(new Vector2(fx, fz));
                }
            }
            if (focus.Count == 0 && map.Nodes != null)
            {
                foreach (var node in map.Nodes)
                {
                    if (node == null) continue;
                    focus.Add(new Vector2(
                        view.UseWorld ? node.WorldX : (node.X - 0.5f) * 100f,
                        view.UseWorld ? node.WorldZ : (node.Y - 0.5f) * 100f));
                }
            }
            float minSpan = Mathf.Min(spanX, spanZ);
            float focusSigma = minSpan * 0.16f;
            float focusSigmaSq2 = Mathf.Max(0.0001f, 2f * focusSigma * focusSigma);

            var rng = new DeterministicRandom(seed ^ 0x6A09E667);
            int starCount = Mathf.Clamp(Mathf.RoundToInt(map.WorldStarCount * 0.60f), 160, 2400);
            for (int i = 0; i < starCount; i++)
            {
                float wx, wz;
                int mode = i % 20;
                if (mode < 11 && focus.Count > 0)
                {
                    var anchor = focus[rng.NextInt(0, focus.Count)];
                    float gx = rng.NextFloat() + rng.NextFloat() + rng.NextFloat() - 1.5f;
                    float gz = rng.NextFloat() + rng.NextFloat() + rng.NextFloat() - 1.5f;
                    wx = anchor.x + gx * minSpan * 0.075f;
                    wz = anchor.y + gz * minSpan * 0.075f;
                }
                else if (mode < 15 && map.Nodes != null && map.Nodes.Length > 0)
                {
                    var anchor = map.Nodes[rng.NextInt(0, map.Nodes.Length)];
                    float ax = anchor != null ? (view.UseWorld ? anchor.WorldX : (anchor.X - 0.5f) * 100f) : centerX;
                    float az = anchor != null ? (view.UseWorld ? anchor.WorldZ : (anchor.Y - 0.5f) * 100f) : centerZ;
                    float gx = rng.NextFloat() + rng.NextFloat() - 1f;
                    float gz = rng.NextFloat() + rng.NextFloat() - 1f;
                    wx = ax + gx * minSpan * 0.055f;
                    wz = az + gz * minSpan * 0.055f;
                }
                else if (mode < 18)
                {
                    float t = rng.NextFloat();
                    wx = view.MinX + t * spanX;
                    float gauss = (rng.NextFloat() + rng.NextFloat() + rng.NextFloat() - 1.5f) * 1.35f;
                    wz = centerZ + (wx - centerX) * -0.34f + gauss * spanZ * 0.05f;
                }
                else
                {
                    wx = view.MinX + rng.NextFloat() * spanX;
                    wz = view.MinZ + rng.NextFloat() * spanZ;
                }

                float px = (wx - view.MinX) / spanX * (width - 1);
                // 纹理像素行 0 在底部：低 Z 放底行，与节点的 WorldToY 方向一致。
                float py = (wz - view.MinZ) / spanZ * (height - 1);
                if (px < -8f || px > width + 8f || py < -8f || py > height + 8f) continue;

                float proximity = 0f;
                for (int f = 0; f < focus.Count; f++)
                {
                    float dx = wx - focus[f].x, dz = wz - focus[f].y;
                    float wgt = (float)System.Math.Exp(-(dx * dx + dz * dz) / focusSigmaSq2);
                    if (wgt > proximity) proximity = wgt;
                }
                float proximityWeight = 0.10f + 0.90f * proximity;
                if (proximityWeight < 0.12f && rng.NextFloat() < 0.55f) continue;

                float mag = (float)System.Math.Pow(rng.NextFloat(), 2.7f);
                float brightness = (0.16f + mag * 0.84f) * proximityWeight;
                if (brightness < 0.045f) continue;
                float radius = 0.48f + mag * 1.35f * (0.55f + 0.45f * proximityWeight);
                Color starColor = TemperatureColor(StarTemperature(rng.NextFloat()));
                SplatStar(r, g, b, width, height, px, py, radius, brightness, starColor);
            }

            var pixels = new Color32[count];
            for (int i = 0; i < count; i++)
            {
                pixels[i] = new Color32(
                    (byte)Mathf.RoundToInt(Mathf.Clamp01(r[i]) * 255f),
                    (byte)Mathf.RoundToInt(Mathf.Clamp01(g[i]) * 255f),
                    (byte)Mathf.RoundToInt(Mathf.Clamp01(b[i]) * 255f), 255);
            }
            texture.SetPixels32(pixels);
            texture.Apply();
            texture.filterMode = FilterMode.Bilinear;
            return texture;
        }

        private static void SplatStar(float[] r, float[] g, float[] b, int width, int height,
            float px, float py, float radius, float brightness, Color color)
        {
            int reach = Mathf.Max(2, Mathf.CeilToInt(radius * (brightness > 0.7f ? 4.2f : 2.0f)));
            int x0 = Mathf.Max(0, (int)System.Math.Floor(px - reach));
            int x1 = Mathf.Min(width - 1, (int)System.Math.Ceiling(px + reach));
            int y0 = Mathf.Max(0, (int)System.Math.Floor(py - reach));
            int y1 = Mathf.Min(height - 1, (int)System.Math.Ceiling(py + reach));
            float invCore = 1f / (2f * radius * radius);
            float halo = radius * 2.4f;
            float invHalo = 1f / (2f * halo * halo);
            for (int y = y0; y <= y1; y++)
            {
                float dy = y - py;
                for (int x = x0; x <= x1; x++)
                {
                    float dx = x - px;
                    float d2 = dx * dx + dy * dy;
                    float core = (float)System.Math.Exp(-d2 * invCore);
                    float glow = (float)System.Math.Exp(-d2 * invHalo) * 0.22f;
                    float value = (core + glow) * brightness * 1.35f;
                    if (value <= 0.001f) continue;
                    int idx = y * width + x;
                    r[idx] += color.r * value;
                    g[idx] += color.g * value;
                    b[idx] += color.b * value;
                }
            }
            if (brightness <= 0.78f) return;
            float spike = radius * 5.5f + brightness * 2.5f;
            float strength = (brightness - 0.78f) * 0.55f;
            for (int k = 1; k <= (int)spike; k++)
            {
                float fall = (float)System.Math.Exp(-(k * k) / (spike * spike * 0.35f)) * strength;
                AddPixel(r, g, b, width, height, (int)px + k, (int)py, color, fall);
                AddPixel(r, g, b, width, height, (int)px - k, (int)py, color, fall);
                AddPixel(r, g, b, width, height, (int)px, (int)py + k, color, fall);
                AddPixel(r, g, b, width, height, (int)px, (int)py - k, color, fall);
            }
        }

        private static void AddPixel(float[] r, float[] g, float[] b, int width, int height,
            int x, int y, Color c, float value)
        {
            if (x < 0 || x >= width || y < 0 || y >= height) return;
            int idx = y * width + x;
            r[idx] += c.r * value;
            g[idx] += c.g * value;
            b[idx] += c.b * value;
        }

        private static float StarTemperature(float u)
        {
            if (u < 0.10f) return 0.86f + 0.14f * (u / 0.10f);
            if (u < 0.25f) return 0.64f + 0.22f * ((u - 0.10f) / 0.15f);
            if (u < 0.48f) return 0.42f + 0.22f * ((u - 0.25f) / 0.23f);
            if (u < 0.75f) return 0.22f + 0.20f * ((u - 0.48f) / 0.27f);
            return 0.02f + 0.20f * ((u - 0.75f) / 0.25f);
        }

        private static Color TemperatureColor(float t)
        {
            if (t < 0.25f)
                return Color.Lerp(new Color(1f, 0.42f, 0.28f, 1f), new Color(1f, 0.72f, 0.45f, 1f), t / 0.25f);
            if (t < 0.50f)
                return Color.Lerp(new Color(1f, 0.72f, 0.45f, 1f), new Color(1f, 0.90f, 0.72f, 1f), (t - 0.25f) / 0.25f);
            if (t < 0.75f)
                return Color.Lerp(new Color(1f, 0.90f, 0.72f, 1f), new Color(0.96f, 0.98f, 1f, 1f), (t - 0.50f) / 0.25f);
            return Color.Lerp(new Color(0.90f, 0.95f, 1f, 1f), new Color(0.62f, 0.78f, 1f, 1f), (t - 0.75f) / 0.25f);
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
