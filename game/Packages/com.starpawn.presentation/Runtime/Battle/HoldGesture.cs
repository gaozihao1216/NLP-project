// 短按 / 长按手势判定。纯逻辑、不依赖 Unity，便于在 SmokeTests 里直接验证。
//
// 约定（多形态技能槽）：
//   短按（在阈值前松开）= 切换显示形态；
//   长按（按住达到阈值当帧触发一次）= 释放当前形态。
// 阈值统一 0.8 s，防止连续操作时误触长按。
// 地图打开、Esc、结算或失焦时必须 Reset，避免按键状态卡死。

namespace StarPawn.Presentation
{
    public struct HoldGesture
    {
        /// <summary>长按判定阈值（秒）。</summary>
        public const float LongPressSeconds = 0.8f;

        public bool Down;
        public bool LongFired;
        public float StartTime;

        /// <summary>按住进度 0..1，供 HUD 画长按进度条；已触发长按或未按下时为 0。</summary>
        public float Progress(float now)
        {
            if (!Down || LongFired) return 0f;
            float p = (now - StartTime) / LongPressSeconds;
            return p < 0f ? 0f : (p > 1f ? 1f : p);
        }

        /// <summary>
        /// 每帧驱动一次。down/held/up 对应 Input.GetKeyDown/GetKey/GetKeyUp。
        /// 返回 0 = 无动作；1 = 短按（松开当帧）；2 = 长按（到阈值当帧，只触发一次）。
        /// </summary>
        public int Step(bool down, bool held, bool up, float now)
        {
            if (down)
            {
                Down = true;
                LongFired = false;
                StartTime = now;
            }
            if (!Down) return 0;
            if (!LongFired && held && now - StartTime >= LongPressSeconds)
            {
                LongFired = true;
                return 2;
            }
            if (up)
            {
                bool shortPress = !LongFired;
                Down = false;
                LongFired = false;
                return shortPress ? 1 : 0;
            }
            // 没有抬起事件但按键已松开（例如失焦丢帧）：只复位，不补发短按。
            if (!held)
            {
                Down = false;
                LongFired = false;
            }
            return 0;
        }

        public void Reset()
        {
            Down = false;
            LongFired = false;
            StartTime = 0f;
        }
    }
}
