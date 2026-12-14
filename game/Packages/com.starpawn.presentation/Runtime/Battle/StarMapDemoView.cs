// 星图灰盒界面：顶部资源栏 + 左侧航线图 + 右侧任务清单与详情。
//
// 全部用 IMGUI 绘制，不依赖场景资产；打开时由 BattleSceneController 停用相机、
// 隐藏战斗视图并抑制 HUD，所以背景不会透出战场。
//
// 数据只读 StarMapSnapshot：任务是否可用已经由门面按剧情 hub 节点条件算好，
// 这里只负责显示与把点击转成 StartStarMapMission。

using UnityEngine;
using StarPawn.Navigation.Contracts;

namespace StarPawn.Presentation
{
    public class StarMapDemoView : MonoBehaviour
    {
        public BattleSceneController Controller;

        private string _selectedKey;
        private Texture2D _white;
        private Texture2D _background;
        private Texture2D _panelAlt;
        private Texture2D _accent;
        private bool _built;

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

        private void OnGUI()
        {
            if (Controller == null || !Controller.StarMapVisible) return;
            var map = Controller.StarMap;
            EnsureBuilt();

            float w = Screen.width, h = Screen.height;
            GUI.color = Color.white;
            GUI.DrawTexture(new Rect(0f, 0f, w, h), _background);
            if (map == null)
            {
                Fill(new Rect(0f, 0f, w, h), _panelDarkColor);
                GUI.Label(new Rect(24f, 24f, w - 48f, 30f), "星图数据未装配（GameServices.StarMaps 为空）", _titleStyle);
                return;
            }

            DrawTopBar(map, w);
            DrawMapPanel(map, w, h);
            DrawMissionPanel(map, w, h);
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

        // ---- 左侧航线图 ----

        private void DrawMapPanel(StarMapSnapshot map, float w, float h)
        {
            float margin = 20f;
            float top = 82f;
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
            var panel = new Rect(x, 82f, w - x - 20f, h - 82f - 20f);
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
