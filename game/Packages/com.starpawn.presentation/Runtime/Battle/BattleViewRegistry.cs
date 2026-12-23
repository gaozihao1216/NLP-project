// EntityId → View 的映射与生命周期管理。
//
// 规则（vertical-slice-plan）：
//   快照出现新实体 → 创建 View；死亡 → Sync 内隐藏；
//   弹丸从快照消失 → 销毁 View（弹丸是瞬态实体，不能无限堆积）。
// BattleEvent 不读 Detail 文案，特效由 Kind + Shot 结构化载荷驱动。

using System.Collections.Generic;
using UnityEngine;
using StarPawn.Combat.Contracts;
using StarPawn.Fleet.Contracts;
using StarPawn.Foundation;
using EntityId = StarPawn.Foundation.EntityId;
using SquadRole = StarPawn.Combat.Contracts.SquadRole;

namespace StarPawn.Presentation
{
    public class BattleViewRegistry : MonoBehaviour
    {
        public BattleFx Fx;

        private readonly Dictionary<EntityId, ShipView> _ships = new Dictionary<EntityId, ShipView>();
        private readonly Dictionary<EntityId, ProjectileView> _projectiles = new Dictionary<EntityId, ProjectileView>();
        private readonly Dictionary<EntityId, ObstacleView> _obstacles = new Dictionary<EntityId, ObstacleView>();

        /// <summary>最近一次快照，供 HUD 查目标位置 / 距离。</summary>
        private readonly Dictionary<EntityId, ShipSnapshot> _lastShips = new Dictionary<EntityId, ShipSnapshot>();
        private readonly Dictionary<EntityId, ObstacleSnapshot> _lastObstacles = new Dictionary<EntityId, ObstacleSnapshot>();
        private readonly HashSet<EntityId> _visibleOpponents = new HashSet<EntityId>();
        private readonly HashSet<EntityId> _presentShips = new HashSet<EntityId>();
        private readonly List<EntityId> _removedShips = new List<EntityId>();

        public void Sync(BattleSnapshot snap)
        {
            if (snap == null) return;

            _visibleOpponents.Clear();
            _presentShips.Clear();
            if (snap.PlayerContacts != null)
                foreach (var contact in snap.PlayerContacts)
                    if (contact.Visibility == VisibilityState.Detected) _visibleOpponents.Add(contact.ShipId);

            HashSet<EntityId> aliveProjectiles = new HashSet<EntityId>();

            ShipSnapshot flagship = null;
            if (snap.Ships != null)
                for (int i = 0; i < snap.Ships.Length; i++)
                {
                    ShipSnapshot candidate = snap.Ships[i];
                    if (candidate.IsAlly && candidate.IsAlive && candidate.Role == SquadRole.Flagship)
                    { flagship = candidate; break; }
                }

            if (snap.Ships != null)
            {
                for (int i = 0; i < snap.Ships.Length; i++)
                {
                    ShipSnapshot s = snap.Ships[i];
                    _presentShips.Add(s.ShipId);
                    _lastShips[s.ShipId] = s;
                    bool visible = snap.PlayerContacts != null ? _visibleOpponents.Contains(s.ShipId) : s.Visibility == VisibilityState.Detected;
                    if (!s.IsAlly && !visible)
                    {
                        ShipView hidden;
                        if (_ships.TryGetValue(s.ShipId, out hidden) && hidden != null)
                            hidden.gameObject.SetActive(false);
                        continue;
                    }
                    ShipView view = GetOrCreateShip(s);
                    view.gameObject.SetActive(true);
                    view.Sync(s, flagship);
                    if (Fx != null)
                    {
                        Fx.SyncEngine(s, view);
                        Fx.SyncCharge(s, view);
                        Fx.SyncSpeedDust(s, view);
                    }
                }
            }

            _removedShips.Clear();
            foreach (var id in _lastShips.Keys)
                if (!_presentShips.Contains(id)) _removedShips.Add(id);
            foreach (var id in _removedShips)
            {
                _lastShips.Remove(id);
                if (!_ships.TryGetValue(id, out var view)) continue;
                _ships.Remove(id);
                if (view != null) Destroy(view.gameObject);
            }

            if (snap.Projectiles != null)
            {
                for (int i = 0; i < snap.Projectiles.Length; i++)
                {
                    ProjectileSnapshot p = snap.Projectiles[i];
                    aliveProjectiles.Add(p.ProjectileId);
                    ProjectileView view;
                    if (!_projectiles.TryGetValue(p.ProjectileId, out view))
                    {
                        GameObject go = new GameObject("ProjectileView");
                        go.transform.SetParent(transform, false);
                        view = go.AddComponent<ProjectileView>();
                        view.Build(p);
                        _projectiles.Add(p.ProjectileId, view);
                    }
                    view.Sync(p);
                }
            }
            if (Fx != null) Fx.SyncProjectiles(snap.Projectiles);

            // 快照里消失的弹丸 = 已命中或超时，销毁视觉。
            List<EntityId> dead = new List<EntityId>();
            foreach (KeyValuePair<EntityId, ProjectileView> kv in _projectiles)
            {
                if (!aliveProjectiles.Contains(kv.Key)) dead.Add(kv.Key);
            }
            for (int i = 0; i < dead.Count; i++)
            {
                Destroy(_projectiles[dead[i]].gameObject);
                _projectiles.Remove(dead[i]);
            }

            if (snap.Obstacles != null)
            {
                for (int i = 0; i < snap.Obstacles.Length; i++)
                {
                    ObstacleSnapshot o = snap.Obstacles[i];
                    _lastObstacles[o.ObstacleId] = o;
                    ObstacleView view;
                    if (!_obstacles.TryGetValue(o.ObstacleId, out view))
                    {
                        GameObject go = new GameObject("ObstacleView");
                        go.transform.SetParent(transform, false);
                        view = go.AddComponent<ObstacleView>();
                        view.Build(o);
                        _obstacles.Add(o.ObstacleId, view);
                    }
                    view.Sync(o);
                }
            }
        }

        /// <summary>消费应用层的换位计划，给受影响的护航舰播放三阶段过渡动画。</summary>
        public void HandleEscortReassignments(EscortReassignment[] plans)
        {
            if (plans == null) return;
            for (int i = 0; i < plans.Length; i++)
            {
                if (plans[i] == null || !plans[i].Success) continue;
                var moves = plans[i].Moves;
                for (int j = 0; j < moves.Length; j++)
                {
                    ShipView view;
                    if (_ships.TryGetValue(moves[j].EscortId, out view))
                        view.BeginSlotTransition(moves[j].From, moves[j].To,
                            ShipView.TransitionSecondsFor(moves[j].From, moves[j].To));
                }
            }
        }

        /// <summary>
        /// 消费本 tick 的战斗事件。snap 传 StepBattle 之后的最新快照（可为 null，退回上一帧缓存）：
        /// 护盾命中判定要读「这一击结算后」的 ShieldBroken / FaceDr / Energy01，缓存快照晚一拍会误判。
        /// </summary>
        public void HandleEvents(BattleEvent[] events, BattleSnapshot snap = null)
        {
            if (events == null || Fx == null) return;

            for (int i = 0; i < events.Length; i++)
            {
                BattleEvent e = events[i];
                switch (e.Kind)
                {
                    case "Fire":
                        if (e.Shot != null)
                        {
                            Vector3 origin = SimMath.ToWorld(e.Shot.Origin);
                            if (e.Shot.Kind == WeaponKind.Beam && e.Shot.ImpactPoint.HasValue)
                            {
                                Fx.Beam(origin, SimMath.ToWorld(e.Shot.ImpactPoint.Value));
                            }
                            else
                            {
                                // 炮口焰按弹种分色：实弹暖黄、制导橙红、热标记青绿。
                                Color fireColor = e.Shot.Kind == WeaponKind.Missile
                                    ? new Color(1f, 0.55f, 0.25f)
                                    : (e.Shot.Kind == WeaponKind.HeatMarker
                                        ? new Color(0.55f, 1f, 0.75f)
                                        : new Color(1f, 0.88f, 0.5f));
                                Fx.MuzzleFlash(origin, SimMath.ToWorldDir(e.Shot.Direction), fireColor, 0.62f, 0.12f);
                            }
                        }
                        break;

                    case "Hit":
                    {
                        Vector3 hitPos = e.HitPosition.HasValue ? SimMath.ToWorld(e.HitPosition.Value) : PositionOfIn(snap, e.TargetId, 1.2f);
                        ShipSnapshot target = FindShip(snap, e.TargetId);
                        if (TryShieldFace(target, hitPos, out Vector3 normal, out float faceDr))
                        {
                            // 护盾接住这一击：着弹面冷青涟漪（亮度随该面 DR），不冒暖色火花。
                            ShipView tv = TryGetShipView(e.TargetId);
                            float sz = tv != null ? Mathf.Clamp(tv.VisualLength * 0.35f, 0.8f, 3.2f) : 1.8f;
                            Fx.ShieldHit(hitPos, normal, faceDr, sz);
                        }
                        else
                        {
                            Fx.Flash(hitPos, new Color(1f, 0.72f, 0.28f), 1.1f, 0.24f);
                            Fx.Sparks(hitPos, Vector3.zero, new Color(1f, 0.78f, 0.42f, 1f), 7, 2.2f, 0.1f, 0.3f);
                        }
                        break;
                    }

                    case "Critical":
                    {
                        Vector3 hitPos = e.HitPosition.HasValue ? SimMath.ToWorld(e.HitPosition.Value) : PositionOfIn(snap, e.TargetId, 1.4f);
                        Fx.Flash(hitPos, new Color(1f, 0.45f, 0.15f), 1.8f, 0.3f);
                        Fx.Sparks(hitPos, Vector3.zero, new Color(1f, 0.6f, 0.25f, 1f), 12, 3f, 0.12f, 0.36f);
                        break;
                    }

                    case "Ricochet":
                    {
                        Vector3 hitPos = e.HitPosition.HasValue ? SimMath.ToWorld(e.HitPosition.Value) : PositionOfIn(snap, e.TargetId, 1.0f);
                        Fx.Flash(hitPos, new Color(0.85f, 0.9f, 1f), 0.6f, 0.15f);
                        break;
                    }

                    case "Destroyed":
                    {
                        Vector3 pos = e.HitPosition.HasValue ? SimMath.ToWorld(e.HitPosition.Value) : PositionOfIn(snap, e.TargetId, 1.5f);
                        Fx.Explosion(pos, new Color(1f, 0.5f, 0.2f), 3.2f, 0.55f);
                        break;
                    }

                    case "ShieldBroken":
                    {
                        Vector3 pos = PositionOfIn(snap, e.TargetId, 2f);
                        Fx.ShieldBreak(pos, ShieldFxSize(e.TargetId));
                        break;
                    }

                    case "ShieldRestored":
                    {
                        Vector3 pos = PositionOfIn(snap, e.TargetId, 2f);
                        Fx.ShieldRestore(pos, ShieldFxSize(e.TargetId));
                        break;
                    }

                    default:
                        break; // PowerLow / LockLost / NotReady 等：暂不做成特效
                }
            }
        }

        /// <summary>护盾类特效的尺寸：按舰体视觉长度取，找不到 View 时给 2.4 km 兜底。</summary>
        private float ShieldFxSize(EntityId id)
        {
            ShipView v = TryGetShipView(id);
            return v != null ? Mathf.Max(1.2f, v.VisualLength * 0.55f) : 2.4f;
        }

        /// <summary>从最新快照里找舰船；没传快照时退回上一帧缓存。</summary>
        private ShipSnapshot FindShip(BattleSnapshot snap, EntityId id)
        {
            if (snap != null && snap.Ships != null)
            {
                for (int i = 0; i < snap.Ships.Length; i++)
                    if (snap.Ships[i].ShipId.Equals(id)) return snap.Ships[i];
                return null;
            }
            ShipSnapshot s;
            return _lastShips.TryGetValue(id, out s) ? s : null;
        }

        /// <summary>
        /// 判定这一击是否被护盾接住。契约里的 Hit 事件还没带护盾字段（ShieldAbsorbed / Face 等），
        /// 先用快照推：来向 = 舰心→着弹点，转舰体坐标判正/侧/后三面，读该面「有效 DR」。
        /// EffectiveDr 在破盾 / 无盾时为 0，能源见底时结算侧会把 DR 削到 0——这两种走装甲命中分支。
        /// 局限：读的是这一击结算后的快照，同 tick 里刚把盾打空的那一发已是 ShieldBroken，会走装甲分支
        /// （破盾本身另有 ShieldBroken 事件播全舰破盾）；无法区分「盾全挡」与「盾挡一部分、其余入舰体」，
        /// 后者只画护盾涟漪、不叠装甲火花。要做到逐发精确，需要 A 在 Hit 事件补结构化的
        /// ShieldAbsorbed / HullPassed / Face。
        /// </summary>
        private static bool TryShieldFace(ShipSnapshot target, Vector3 hitPos, out Vector3 normal, out float faceDr)
        {
            normal = Vector3.forward;
            faceDr = 0f;
            if (target == null || !target.HasShield || target.ShieldBroken) return false;
            if (target.Energy01 <= 0.001f) return false;

            Vector3 shipPos = SimMath.ToWorld(target.X, target.Y, target.Z);
            Vector3 d = hitPos - shipPos;
            float len = d.magnitude;
            if (len < 1e-4f) return false;
            d = d / len;
            normal = d;

            Quaternion inv = Quaternion.Inverse(Quaternion.Euler(target.Pitch, target.Yaw, target.Roll));
            float cos = (inv * d).z;
            faceDr = cos >= 0.70710678f ? target.FaceDrFront
                : (cos <= -0.70710678f ? target.FaceDrRear : target.FaceDrSide);
            return faceDr > 0.01f;
        }

        private Vector3 PositionOfIn(BattleSnapshot snap, EntityId id, float fallbackScaleHint)
        {
            ShipSnapshot s = FindShip(snap, id);
            if (s != null) return SimMath.ToWorld(s.X, s.Y, s.Z);
            return PositionOf(id, fallbackScaleHint);
        }

        /// <summary>事件目标的位置（供特效落点）。找不到实体时返回原点并给出最大可见尺寸提示。</summary>
        private Vector3 PositionOf(EntityId id, float fallbackScaleHint)
        {
            ShipSnapshot s;
            if (_lastShips.TryGetValue(id, out s)) return SimMath.ToWorld(s.X, s.Y, s.Z);

            ObstacleSnapshot o;
            if (_lastObstacles.TryGetValue(id, out o)) return SimMath.ToWorld(o.X, o.Y, o.Z);

            return Vector3.zero;
        }

        public ShipSnapshot TryGetShipSnapshot(EntityId id)
        {
            ShipSnapshot s;
            return _lastShips.TryGetValue(id, out s) ? s : null;
        }

        public ShipView TryGetShipView(EntityId id)
        {
            ShipView v;
            return _ships.TryGetValue(id, out v) ? v : null;
        }

        private ShipView GetOrCreateShip(ShipSnapshot s)
        {
            ShipView view;
            if (_ships.TryGetValue(s.ShipId, out view)) return view;

            GameObject go = new GameObject("ShipView");
            go.transform.SetParent(transform, false);
            view = go.AddComponent<ShipView>();
            view.Build(s);
            _ships.Add(s.ShipId, view);
            return view;
        }

        /// <summary>重开局：销毁全部 View，清空映射。</summary>
        public void ResetAll()
        {
            foreach (KeyValuePair<EntityId, ShipView> kv in _ships)
            {
                if (kv.Value != null) Destroy(kv.Value.gameObject);
            }
            foreach (KeyValuePair<EntityId, ProjectileView> kv in _projectiles)
            {
                if (kv.Value != null) Destroy(kv.Value.gameObject);
            }
            foreach (KeyValuePair<EntityId, ObstacleView> kv in _obstacles)
            {
                if (kv.Value != null) Destroy(kv.Value.gameObject);
            }
            _ships.Clear();
            _projectiles.Clear();
            _obstacles.Clear();
            _lastShips.Clear();
            _lastObstacles.Clear();
        }
    }
}
