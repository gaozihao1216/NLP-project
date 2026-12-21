// 对抗措施运行时状态。CD 与激活时长分开记录，延长 / 重开会重新构造。

using StarPawn.Combat.Contracts;
using StarPawn.Foundation;

namespace StarPawn.Combat.Domain
{
    /// <summary>单舰某种对抗措施的运行时状态。</summary>
    public sealed class CountermeasureState
    {
        public CountermeasureDefinition Definition;
        public float ReadyAt;
        public float ActiveUntil;
        /// <summary>本次激活实际生效的冷却总时长（含释放舰控制系统升级后的倍率）。</summary>
        public float CooldownSeconds;

        public bool IsActive(float now) => Definition != null && now < ActiveUntil;
        public bool IsReady(float now) => Definition == null || now >= ReadyAt;

        public float Cooldown01(float now)
        {
            float total = CooldownSeconds > 0f ? CooldownSeconds
                : (Definition != null ? Definition.CooldownSeconds : 0f);
            if (Definition == null || total <= 0f || now >= ReadyAt) return 1f;
            float remain = ReadyAt - now;
            float p = 1f - remain / total;
            return p < 0f ? 0f : (p > 1f ? 1f : p);
        }

        public float Remaining01(float now)
        {
            if (!IsActive(now) || Definition == null || Definition.DurationSeconds <= 0f) return 0f;
            float remain = ActiveUntil - now;
            float p = remain / Definition.DurationSeconds;
            return p < 0f ? 0f : (p > 1f ? 1f : p);
        }
    }

    /// <summary>
    /// 热诱弹诱饵。它是独立实体但不是舰船：不进 Ships、不进视野记录、不参与胜负 / 战损。
    /// 当前版本只提供状态与到期回收；制导弹读取它将属于后续实现。
    /// </summary>
    public sealed class HeatFlareDecoy
    {
        public EntityId Id;
        public EntityId OwnerId;
        public Vec3 Pos;
        public Vec3 Velocity;
        public float Strength;
        public float SpawnedAt;
        public float ExpiresAt;

        public bool IsAlive(float now) => now < ExpiresAt;
    }
}
