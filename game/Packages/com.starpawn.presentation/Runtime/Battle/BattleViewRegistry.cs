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

        public void HandleEvents(BattleEvent[] events)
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
                            if (e.Shot.Kind == WeaponKind.Beam && e.Shot.ImpactPoint.HasValue)
                                Fx.Beam(SimMath.ToWorld(e.Shot.Origin), SimMath.ToWorld(e.Shot.ImpactPoint.Value));
                            else
                                Fx.Flash(SimMath.ToWorld(e.Shot.Origin),
                                    new Color(1f, 0.9f, 0.45f), 0.55f, 0.12f);
                        }
                        break;

                    case "Hit":
                        Fx.Flash((e.HitPosition.HasValue ? SimMath.ToWorld(e.HitPosition.Value) : PositionOf(e.TargetId, 1.2f)),
                            new Color(1f, 0.75f, 0.25f), 1.1f);
                        break;

                    case "Critical":
                        Fx.Flash((e.HitPosition.HasValue ? SimMath.ToWorld(e.HitPosition.Value) : PositionOf(e.TargetId, 1.4f)),
                            new Color(1f, 0.45f, 0.15f), 1.8f, 0.3f);
                        break;

                    case "Ricochet":
                        Fx.Flash((e.HitPosition.HasValue ? SimMath.ToWorld(e.HitPosition.Value) : PositionOf(e.TargetId, 1.0f)),
                            new Color(0.85f, 0.9f, 1f), 0.6f, 0.15f);
                        break;

                    case "Destroyed":
                        Fx.Flash((e.HitPosition.HasValue ? SimMath.ToWorld(e.HitPosition.Value) : PositionOf(e.TargetId, 1.5f)),
                            new Color(1f, 0.5f, 0.2f), 3.5f, 0.5f);
                        break;

                    default:
                        break; // PowerLow / LockLost / NotReady 等：灰盒阶段不做成特效
                }
            }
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
