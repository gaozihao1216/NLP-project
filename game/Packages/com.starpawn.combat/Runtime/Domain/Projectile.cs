// 炮弹。留 PrevPos 是为了做扫掠碰撞：弹速 220 km/s × 1/30 s = 7.3 km/tick，
// 而舰体半径只有 0.2–0.37 km，点检测必然穿透。

using StarPawn.Combat.Contracts;
using StarPawn.Foundation;

namespace StarPawn.Combat.Domain
{
    public sealed class Projectile
    {
        public EntityId Id;
        public EntityId OwnerId;
        public bool FromAlly;

        public Vec3 Pos;
        public Vec3 PrevPos;
        /// <summary>世界系速度 = 发射舰速度 + 炮口方向 × 弹速。追击更快、迎头更慢。</summary>
        public Vec3 Vel;

        public float Damage;
        /// <summary>伤害通道。装甲的减伤按它分支，不按弹丸外观分支。</summary>
        public DamageChannel Channel = DamageChannel.Kinetic;
        public float MaxRangeKm;
        public float TravelledKm;
        public bool Alive = true;

        // ---- 制导炮弹（行为层，数据字段已就位）----
        /// <summary>是否制导弹。false 的普通弹走原来的直线扫掠，不看下面任何字段。</summary>
        public bool Guided;
        /// <summary>发射者类型：主舰发射的制导弹受热诱弹干扰；僚机发射的自锁弹不受干扰。</summary>
        public bool LaunchedByWingman;
        /// <summary>锁定的目标舰。主舰版开局锁定；僚机版自锁后填入。</summary>
        public EntityId TargetId;
        /// <summary>直线飞行距离（km）：主舰版先直飞这么远再进入寻的。</summary>
        public float GuidedFlightKm;
        /// <summary>自锁距离（km）：僚机版飞行中目标进入此距离即自锁。</summary>
        public float HomingRangeKm;
        /// <summary>是否已进入寻的/自锁阶段。</summary>
        public bool HomingActive;
        /// <summary>热诱弹影响下本次寻的是否被判定脱把。命中结算读它，不重抽随机数。</summary>
        public bool Decoyed;
        /// <summary>本弹是否已做过脱把判定。每弹只消费一次 RNG，避免概率按 tick 放大。</summary>
        public bool DecoyChecked;
    }
}
