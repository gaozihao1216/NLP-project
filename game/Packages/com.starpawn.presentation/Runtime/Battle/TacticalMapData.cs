using System;
using System.Collections.Generic;
using StarPawn.Combat.Contracts;
using StarPawn.Foundation;

namespace StarPawn.Presentation
{
    /// <summary>球坐标：距离 km、方位角从 +Z 朝 +X、仰角朝 +Y，角度单位为度。</summary>
    public readonly struct MapSphericalPosition
    {
        public readonly float RadiusKm;
        public readonly float AzimuthDeg;
        public readonly float ElevationDeg;

        public MapSphericalPosition(float radiusKm, float azimuthDeg, float elevationDeg)
        {
            RadiusKm = radiusKm;
            AzimuthDeg = azimuthDeg;
            ElevationDeg = elevationDeg;
        }

        public static MapSphericalPosition FromOffset(Vec3 offset)
        {
            float radius = offset.Length;
            if (radius < 1e-6f) return new MapSphericalPosition(0f, 0f, 0f);
            return new MapSphericalPosition(radius,
                (float)(Math.Atan2(offset.X, offset.Z) * 180.0 / Math.PI),
                (float)(Math.Atan2(offset.Y, Math.Sqrt(offset.X * offset.X + offset.Z * offset.Z)) * 180.0 / Math.PI));
        }

        public Vec3 ToOffset()
        {
            double azimuth = AzimuthDeg * Math.PI / 180.0;
            double elevation = ElevationDeg * Math.PI / 180.0;
            return new Vec3((float)(RadiusKm * Math.Cos(elevation) * Math.Sin(azimuth)),
                (float)(RadiusKm * Math.Sin(elevation)),
                (float)(RadiusKm * Math.Cos(elevation) * Math.Cos(azimuth)));
        }
    }

    public sealed class TacticalMapEntry
    {
        public EntityId Id;
        public bool IsObstacle;
        public bool IsAlly;
        /// <summary>LastKnown 残影：地图可显示，3D 视野不显示。</summary>
        public bool IsGhost;
        public VisibilityState Visibility = VisibilityState.Detected;
        public Vec3 WorldPositionKm;
        public MapSphericalPosition Position;
        public float RadiusKm;
        public ContentId DefinitionId;
        public bool IsFlagship;
        /// <summary>舰种 / 角色用于同一舰型下的图标细分，如旗舰、僚机、巡逻舰。</summary>
        public UnitKind UnitKind = UnitKind.Core;
        public SquadRole Role = SquadRole.Escort;
        public DetectionChannel DetectedBy;
        public bool FireControlAvailable;
        public bool RegularLockAllowed;
        public float? HullIntegrity01;
    }

    /// <summary>快照的地图投影，原点与范围读取战场定义，世界坐标保留供后续选点导航使用。</summary>
    public sealed class TacticalMapData
    {
        private readonly List<TacticalMapEntry> _entries = new List<TacticalMapEntry>();
        public IReadOnlyList<TacticalMapEntry> Entries => _entries;
        public Vec3 OriginKm { get; private set; }
        public float DisplayRadiusKm { get; private set; }
        /// <summary>护航/突破任务的航线；普通战斗为 null。</summary>
        public BattleRoute Route { get; private set; }
        /// <summary>护航/突破任务的运输舰与进度快照；普通战斗为 null。</summary>
        public ConvoySnapshot Convoy { get; private set; }

        public void Reset(BattleSnapshot snapshot)
        {
            OriginKm = snapshot != null ? snapshot.BattlefieldCenterKm : Vec3.Zero;
            DisplayRadiusKm = snapshot != null ? snapshot.BattlefieldRadiusKm : 1000f;
            Refresh(snapshot);
        }

        public void Refresh(BattleSnapshot snapshot)
        {
            _entries.Clear();
            Convoy = snapshot != null ? snapshot.Convoy : null;
            Route = Convoy != null ? Convoy.Route : null;
            if (snapshot == null) return;
            if (snapshot.Ships != null)
                foreach (var ship in snapshot.Ships)
                {
                    if (!ship.IsAlive || (!ship.IsAlly && snapshot.PlayerContacts != null)) continue;
                    if (!ship.IsAlly && ship.Visibility == VisibilityState.Unknown) continue;
                    bool ghost = !ship.IsAlly && ship.Visibility == VisibilityState.LastKnown;
                    Vec3 pos = ghost
                        ? new Vec3(ship.LastKnownX, ship.LastKnownY, ship.LastKnownZ)
                        : new Vec3(ship.X, ship.Y, ship.Z);
                    var entry = Add(ship.ShipId, false, ship.IsAlly, pos, 0f, ship.Visibility, ghost);
                    entry.DefinitionId = ghost ? default : ship.DefinitionId;
                    entry.IsFlagship = ship.IsAlly && ship.Role == SquadRole.Flagship;
                    entry.UnitKind = ghost ? UnitKind.Core : ship.UnitKind;
                    entry.Role = ghost ? SquadRole.Escort : ship.Role;
                    entry.DetectedBy = ship.DetectedBy;
                    entry.FireControlAvailable = !ghost && ship.CanLock;
                    entry.RegularLockAllowed = !ghost && ship.LockPermission == LockPermission.RegularLockable;
                    entry.HullIntegrity01 = ship.IsAlly || (!ghost && ship.HasHealthInfo) ? ship.Health01 : (float?)null;
                }
            if (snapshot.PlayerContacts != null)
                foreach (var contact in snapshot.PlayerContacts)
                {
                    if (contact.Visibility == VisibilityState.Unknown) continue;
                    bool ghost = contact.Visibility == VisibilityState.LastKnown;
                    var entry = Add(contact.ShipId, false, false, contact.PositionKm, 0f, contact.Visibility, ghost);
                    entry.DefinitionId = ghost ? default : contact.KnownDefinitionId;
                    entry.UnitKind = UnitKind.Core;
                    entry.Role = SquadRole.Escort;
                    entry.DetectedBy = contact.DetectedBy;
                    entry.FireControlAvailable = !ghost && contact.FireControlAvailable;
                    entry.RegularLockAllowed = !ghost && contact.RegularLockAllowed;
                    entry.HullIntegrity01 = ghost ? null : contact.HullIntegrity01;
                }
            if (snapshot.Obstacles != null)
                foreach (var rock in snapshot.Obstacles)
                    if (rock.IsAlive)
                        Add(rock.ObstacleId, true, false, new Vec3(rock.X, rock.Y, rock.Z), rock.RadiusKm);
        }

        private TacticalMapEntry Add(EntityId id, bool obstacle, bool ally, Vec3 world, float radius,
            VisibilityState visibility = VisibilityState.Detected, bool ghost = false)
        {
            var spherical = MapSphericalPosition.FromOffset(world - OriginKm);
            var entry = new TacticalMapEntry
            {
                Id = id, IsObstacle = obstacle, IsAlly = ally,
                Visibility = visibility, IsGhost = ghost,
                WorldPositionKm = world, Position = spherical, RadiusKm = radius
            };
            _entries.Add(entry);
            return entry;

        }
    }
}
