// 底部多形态技能栏（4 槽，图标主体，不显示名称 / 状态 / 提示文案）。
//
// 槽位：
//   0 热诱弹（B）
//   1 电子战（H 短按切换 电磁屏蔽 N ↔ 主动探测 T；H 长按释放当前形态）
//   2 武器（Z 短按在 主炮 → 镭射炮 → 制导炮弹 三形态间切换；Z 长按按住开火）
//   3 僚机（V 短按切换僚机类型；V 长按执行部署 / 接管 / 释放）
//
// 图标态表达：
//   左上角键位角标 = 槽位主控键（B / H / Z / V）
//   右上角圆点     = 形态位置（多形态槽）
//   灰度 / 擦除渐变 = 未就绪：禁用 / 无此武器 / 装填中为全灰；
//                    冷却中 彩色自左向右擦出（灰→彩），生效中 彩色自左向右被灰吞掉（彩→灰），
//                    分界处有一条约 12 px 的柔和羽化线，表现为「一半彩色一半灰色」
//   正中数字       = 冷却剩余秒数 / 持续剩余秒数（≥1 显示整数，0~1 显示一位小数，无单位后缀）
//   底部中央数字   = 武器槽 已装填/总数（如 3/4，满装也显示 4/4；没装该炮种为 0/0）
//   槽底细黄条     = 长按进度（到 0.8 s 触发长按后归零）
//   绿色边框       = 生效中 / 可接管
//
// 多形态槽统一「短按切换显示、长按 0.8 s 释放」，手势判定在 BattleInputController。
// 本类只读快照与输入层状态；`_activeTotals` 只记录「本次生效的初始时长」用于把
// ActiveRemainingSeconds 换算成 0..1 的衰减比例（快照里没有持续总时长）。

using System.Collections.Generic;
using UnityEngine;
using StarPawn.Combat.Contracts;
using StarPawn.Foundation;
using EntityId = StarPawn.Foundation.EntityId;

namespace StarPawn.Presentation
{
    public sealed class BattleSkillBar
    {
        private const float SlotSize = 72f;
        private const float SlotGap = 4f;
        private const float IconSize = 56f;

        private static GUIStyle _badgeStyle;
        private static GUIStyle _countStyle;
        private static GUIStyle _centerStyle;
        private static readonly Color CenterTextColor = new Color(1f, 0.93f, 0.62f);

        // 技能 id → 本次生效的总时长（秒）。生效开始时取快照里接近满值的 ActiveRemainingSeconds，
        // 只在「彩→灰」衰减和居中倒计时时用；没有持续时间的开关型技能不会进这里。
        private readonly Dictionary<string, float> _activeTotals = new Dictionary<string, float>();

        private struct FormView
        {
            public string Id;
            public string FallbackId;
            public string Key;
            public string CountText;
            public string CenterText;
            public int FormIndex;
            public int FormCount;
            public float Hold01;
            public float ReloadOverlay01;
            public float Color01; // 1 = 原色，0 = 全灰，中间值 = 灰彩混合
            public bool ActiveFrame;
        }

        public void Draw(BattleSceneController controller, BattleInputController input, BattleSnapshot snap, ShipSnapshot player)
        {
            if (controller == null || snap == null) return;

            float pitch = SlotSize + SlotGap;
            float totalWidth = SlotSize * 4f + SlotGap * 3f;
            float x = (Screen.width - totalWidth) / 2f;
            // 底边位置与旧版一致（Screen.height - 115）。
            float y = Screen.height - 115f - SlotSize;
            bool iconsVisible = controller.IconVisibility.ShowHudIcons(controller.BuildIconContext());
            EntityId owner = player == null ? default(EntityId) : player.ShipId;

            DrawSlot(controller, new Rect(x, y, SlotSize, SlotSize),
                BuildFlare(snap, owner), iconsVisible);
            DrawSlot(controller, new Rect(x + pitch, y, SlotSize, SlotSize),
                BuildElectronic(input, snap, player, owner), iconsVisible);
            DrawSlot(controller, new Rect(x + pitch * 2f, y, SlotSize, SlotSize),
                BuildWeapon(input, player), iconsVisible);
            DrawSlot(controller, new Rect(x + pitch * 3f, y, SlotSize, SlotSize),
                BuildWingman(controller, input, snap, owner), iconsVisible);
        }

        private FormView BuildFlare(BattleSnapshot snap, EntityId owner)
        {
            ShipSkillSnapshot flare = BattleHudData.FindSkill(snap, owner, BattleHudData.HeatFlare);
            float color01;
            string center;
            if (!TryActive(BattleHudData.HeatFlare, flare.ActiveRemainingSeconds, out color01, out center))
            {
                if (!TryCooldown(flare, out color01, out center))
                    color01 = string.IsNullOrEmpty(flare.DisabledReason) ? 1f : 0f;
            }
            return new FormView
            {
                Id = BattleHudData.HeatFlare,
                FallbackId = BattleHudData.HeatFlare,
                Key = "B",
                CenterText = center,
                FormIndex = 0,
                FormCount = 1,
                ReloadOverlay01 = CooldownOverlay(flare),
                Color01 = color01,
                ActiveFrame = flare.ActiveRemainingSeconds > 0f
            };
        }

        private FormView BuildElectronic(BattleInputController input, BattleSnapshot snap,
            ShipSnapshot player, EntityId owner)
        {
            int form = input != null ? ClampInt(input.ElectronicFormIndex, 0, 1) : 0;
            float hold = input != null ? input.ElectronicHold01 : 0f;
            if (form == 0)
            {
                ShipSkillSnapshot jam = BattleHudData.FindSkill(snap, owner, BattleHudData.Jam);
                float color01;
                string center;
                if (!TryActive(BattleHudData.Jam, jam.ActiveRemainingSeconds, out color01, out center))
                {
                    if (!TryCooldown(jam, out color01, out center))
                        color01 = string.IsNullOrEmpty(jam.DisabledReason) ? 1f : 0f;
                }
                return new FormView
                {
                    Id = BattleHudData.Jam,
                    FallbackId = BattleHudData.Jam,
                    Key = "H",
                    CenterText = center,
                    FormIndex = 0,
                    FormCount = 2,
                    Hold01 = hold,
                    ReloadOverlay01 = CooldownOverlay(jam),
                    Color01 = color01,
                    ActiveFrame = jam.ActiveRemainingSeconds > 0f
                };
            }

            // 主动探测是开关、没有持续时间，不参与渐变与倒计时。
            bool active = player != null && player.SensorMode == SensorMode.Active;
            return new FormView
            {
                Id = BattleHudData.ActiveSensor,
                FallbackId = BattleHudData.ActiveSensor,
                Key = "H",
                FormIndex = 1,
                FormCount = 2,
                Hold01 = hold,
                Color01 = player == null ? 0f : 1f,
                ActiveFrame = active
            };
        }

        private static FormView BuildWeapon(BattleInputController input, ShipSnapshot player)
        {
            WeaponKind[] kinds = BattleHudData.WeaponForms(player);
            int selectedIndex = 0;
            if (kinds.Length > 0 && input != null && input.SelectedWeapon.HasValue)
            {
                int found = System.Array.IndexOf(kinds, input.SelectedWeapon.Value);
                if (found >= 0) selectedIndex = found;
            }

            float hold = input != null ? input.WeaponHold01 : 0f;
            if (kinds.Length == 0)
            {
                return new FormView
                {
                    Id = BattleHudData.WeaponCannon,
                    FallbackId = BattleHudData.WeaponCannon,
                    Key = "Z",
                    CountText = "0/0",
                    FormIndex = 0,
                    FormCount = 1,
                    Hold01 = hold,
                    Color01 = 0f
                };
            }

            WeaponKind kind = kinds[selectedIndex];
            int total = 0, loaded = 0;
            float minProgress = 1f;
            if (player?.Turrets != null)
            {
                for (int i = 0; i < player.Turrets.Length; i++)
                {
                    TurretSnapshot turret = player.Turrets[i];
                    if (turret == null || turret.Kind != kind) continue;
                    total++;
                    if (turret.Loaded) loaded++;
                    else if (turret.Reload01 < minProgress) minProgress = turret.Reload01;
                }
            }
            float overlay = total > 0 && loaded < total ? Mathf.Clamp01(1f - minProgress) : 0f;
            return new FormView
            {
                Id = BattleHudData.WeaponIconId(kind),
                FallbackId = BattleHudData.WeaponIconId(kind),
                Key = "Z",
                CountText = loaded + "/" + total,
                FormIndex = selectedIndex,
                FormCount = kinds.Length > 1 ? kinds.Length : 1,
                Hold01 = hold,
                ReloadOverlay01 = overlay,
                Color01 = total == 0 || loaded == 0 ? 0f : 1f
            };
        }

        private FormView BuildWingman(BattleSceneController controller, BattleInputController input,
            BattleSnapshot snap, EntityId owner)
        {
            string[] forms = BattleHudData.WingmanForms(snap, owner);
            int index = input != null ? ClampInt(input.WingmanFormIndex, 0, forms.Length > 1 ? forms.Length - 1 : 0) : 0;
            string skillId = forms.Length > 0 ? forms[index] : BattleHudData.Wingman;
            WingmanSlotState wingman = BattleHudData.ResolveWingman(snap, owner, controller.SkillSelectionActive, skillId);
            bool canAct = wingman.Action == WingmanAction.TakeControl || wingman.Action == WingmanAction.Release;

            float color01;
            string center;
            if (!TryActive(skillId, wingman.Status.ActiveRemainingSeconds, out color01, out center))
            {
                if (!TryCooldown(wingman.Status, out color01, out center))
                    color01 = !canAct && !string.IsNullOrEmpty(wingman.Status.DisabledReason) ? 0f : 1f;
            }
            int count = forms.Length > 1 ? forms.Length : 1;
            return new FormView
            {
                Id = skillId,
                FallbackId = BattleHudData.Wingman,
                Key = "V",
                CenterText = center,
                FormIndex = index,
                FormCount = count,
                Hold01 = input != null ? input.WingmanHold01 : 0f,
                ReloadOverlay01 = CooldownOverlay(wingman.Status),
                Color01 = color01,
                ActiveFrame = canAct
            };
        }

        /// <summary>生效中：图标由彩→灰（1→0），中心显示剩余秒数；同时维护本次生效总时长。</summary>
        private bool TryActive(string key, float activeRemaining, out float color01, out string center)
        {
            color01 = 0f;
            center = null;
            if (activeRemaining <= 0f)
            {
                _activeTotals.Remove(key);
                return false;
            }
            float total;
            if (!_activeTotals.TryGetValue(key, out total) || activeRemaining > total)
                total = activeRemaining;
            _activeTotals[key] = total;
            color01 = total > 0f ? Mathf.Clamp01(activeRemaining / total) : 0f;
            center = FormatSeconds(activeRemaining);
            return true;
        }

        /// <summary>冷却中：图标由灰→彩（0→1），中心显示剩余秒数。</summary>
        private static bool TryCooldown(ShipSkillSnapshot state, out float color01, out string center)
        {
            color01 = 0f;
            center = null;
            if (state.CooldownRemainingSeconds <= 0f) return false;
            color01 = state.CooldownSeconds > 0f
                ? 1f - Mathf.Clamp01(state.CooldownRemainingSeconds / state.CooldownSeconds)
                : 0f;
            center = FormatSeconds(state.CooldownRemainingSeconds);
            return true;
        }

        /// <summary>倒计时文本：≥1 秒显示整数，0~1 秒显示一位小数；不带单位后缀。</summary>
        private static string FormatSeconds(float seconds)
        {
            if (seconds <= 0f) return null;
            return seconds >= 1f ? ((int)seconds).ToString() : seconds.ToString("0.0");
        }

        private void DrawSlot(BattleSceneController controller, Rect rect, FormView view, bool iconsVisible)
        {
            GUI.Box(rect, "");
            if (view.ActiveFrame) BattleHud.Frame(rect, new Color(0.25f, 0.75f, 0.64f), 1f);
            GUI.color = Color.white;

            var icon = new Rect(rect.x + (rect.width - IconSize) * 0.5f,
                rect.y + (rect.height - IconSize) * 0.5f, IconSize, IconSize);

            if (iconsVisible)
            {
                // 灰底 + 原色自左向右「擦除式」叠加：Color01 是彩色部分的宽度占比，
                // 分界处留一条羽化过渡带（约 12 px），而不是整图按透明度混色。
                DrawTwoTone(icon,
                    controller.Icons.Resolve(view.Id, view.FallbackId),
                    controller.Icons.ResolveGray(view.Id, view.FallbackId),
                    view.Color01);
                if (view.ReloadOverlay01 > 0f)
                {
                    float remaining = Mathf.Clamp01(view.ReloadOverlay01);
                    BattleHud.Paint(new Rect(icon.x, icon.y + icon.height * (1f - remaining),
                        icon.width, icon.height * remaining), new Color(0.05f, 0.13f, 0.22f, 0.68f));
                }
            }

            // 键位角标：图标左上角。
            var badge = new Rect(icon.x - 2f, icon.y - 2f, 18f, 18f);
            BattleHud.Paint(badge, new Color(0.04f, 0.09f, 0.16f, 0.92f));
            BattleHud.Frame(badge, new Color(0.45f, 0.72f, 0.92f), 1f);
            GUI.Label(badge, view.Key, BadgeStyle());

            // 形态圆点：图标右上角。
            if (view.FormCount > 1)
            {
                float px = icon.xMax - 2f - (view.FormCount - 1) * 6f;
                for (int i = 0; i < view.FormCount; i++)
                {
                    bool on = i == view.FormIndex;
                    BattleHud.Paint(new Rect(px + i * 6f, icon.y + 1f, 4f, 4f),
                        on ? new Color(0.55f, 0.85f, 1f) : new Color(0.25f, 0.32f, 0.4f, 0.9f));
                }
            }

            // 居中倒计时：冷却 / 持续剩余秒数，淡黄字、无底片。
            if (!string.IsNullOrEmpty(view.CenterText))
            {
                GUI.color = CenterTextColor;
                GUI.Label(new Rect(icon.x, icon.y + 17f, icon.width, 22f), view.CenterText, CenterStyle());
                GUI.color = Color.white;
            }

            // 装填计数：图标中下部（如 3/4）。
            if (!string.IsNullOrEmpty(view.CountText))
            {
                const float plateWidth = 40f;
                var plate = new Rect(icon.x + (icon.width - plateWidth) * 0.5f, icon.yMax - 19f, plateWidth, 15f);
                BattleHud.Paint(plate, new Color(0.03f, 0.08f, 0.14f, 0.82f));
                GUI.Label(new Rect(plate.x, plate.y - 1f, plate.width, 16f), view.CountText, CountStyle());
            }

            // 长按进度条：按住但未到 0.8 s 时填充；到阈值触发长按后归零。
            if (view.Hold01 > 0f)
            {
                BattleHud.Paint(new Rect(rect.x + 1f, rect.y + rect.height - 4f,
                    (rect.width - 2f) * Mathf.Clamp01(view.Hold01), 2f), new Color(1f, 0.78f, 0.3f));
            }
        }

        /// <summary>
        /// 双色擦除式绘制：左侧 <paramref name="color01"/> 宽度为原色，右侧为灰度，
        /// 分界处用宽度 <paramref name="featherPx"/> 的羽化带做「一条线」柔和过渡。
        /// 彩色区域通过 <c>DrawTextureWithTexCoords</c> 只采样原贴图对应子矩形，不生成额外贴图。
        /// </summary>
        private static void DrawTwoTone(Rect icon, Texture2D colorTexture, Texture2D grayTexture,
            float color01, float featherPx = 12f)
        {
            color01 = Mathf.Clamp01(color01);
            GUI.color = Color.white;
            if (color01 <= 0f)
            {
                GUI.DrawTexture(icon, grayTexture);
                return;
            }
            if (color01 >= 1f)
            {
                GUI.DrawTexture(icon, colorTexture);
                return;
            }

            GUI.DrawTexture(icon, grayTexture);

            float width = icon.width;
            float boundary = color01 * width;
            float half = Mathf.Min(featherPx * 0.5f, width * 0.5f);
            float solidEnd = Mathf.Clamp(boundary - half, 0f, width);
            if (solidEnd > 0f) DrawTextureSlice(icon, colorTexture, 0f, solidEnd, 1f);

            float featherStart = solidEnd;
            float featherEnd = Mathf.Clamp(boundary + half, 0f, width);
            float span = featherEnd - featherStart;
            if (span > 0f)
            {
                // 羽化带按像素切片叠画，alpha 由 1 平滑降到 0（smoothstep），形成柔和的分界线。
                int slices = (int)span;
                if (slices < 1) slices = 1;
                for (int i = 0; i < slices; i++)
                {
                    float x0 = featherStart + span * i / slices;
                    float x1 = featherStart + span * (i + 1) / slices;
                    float t = ((x0 + x1) * 0.5f - featherStart) / span;
                    float alpha = 1f - t;
                    alpha = alpha * alpha * (3f - 2f * alpha);
                    DrawTextureSlice(icon, colorTexture, x0, x1, alpha);
                }
            }
            GUI.color = Color.white;
        }

        private static void DrawTextureSlice(Rect icon, Texture2D texture, float x0, float x1, float alpha)
        {
            if (x1 <= x0) return;
            var dest = new Rect(icon.x + x0, icon.y, x1 - x0, icon.height);
            var uv = new Rect(x0 / icon.width, 0f, (x1 - x0) / icon.width, 1f);
            GUI.color = new Color(1f, 1f, 1f, alpha);
            GUI.DrawTextureWithTexCoords(dest, texture, uv);
        }

        private static GUIStyle BadgeStyle()
        {
            if (_badgeStyle == null)
                _badgeStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = 11
                };
            return _badgeStyle;
        }

        private static GUIStyle CountStyle()
        {
            if (_countStyle == null)
                _countStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = 12
                };
            return _countStyle;
        }

        private static GUIStyle CenterStyle()
        {
            if (_centerStyle == null)
                _centerStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = 13
                };
            return _centerStyle;
        }

        private static float CooldownOverlay(ShipSkillSnapshot state)
        {
            if (state.CooldownRemainingSeconds <= 0f || state.CooldownSeconds <= 0f) return 0f;
            return Mathf.Clamp01(state.CooldownRemainingSeconds / state.CooldownSeconds);
        }

        private static int ClampInt(int value, int min, int max)
            => value < min ? min : (value > max ? max : value);
    }
}
