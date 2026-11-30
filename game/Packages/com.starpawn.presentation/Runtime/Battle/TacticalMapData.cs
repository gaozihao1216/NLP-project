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
        public Vec3 WorldPositionKm;
        public MapSphericalPosition Position;
        public float RadiusKm;
    }

    /// <summary>快照的地图投影，原点与范围读取战场定义，世界坐标保留供后续选点导航使用。</summary>
    public sealed class TacticalMapData
    {
        private readonly List<TacticalMapEntry> _entries = new List<TacticalMapEntry>();
        public IReadOnlyList<TacticalMapEntry> Entries => _entries;
        public Vec3 OriginKm { get; private set; }
        public float DisplayRadiusKm { get; private set; }

        public void Reset(BattleSnapshot snapshot)
        {
            OriginKm = snapshot != null ? snapshot.BattlefieldCenterKm : Vec3.Zero;
            DisplayRadiusKm = snapshot != null ? snapshot.BattlefieldRadiusKm : 1000f;
            Refresh(snapshot);
        }

        public void Refresh(BattleSnapshot snapshot)
        {
            _entries.Clear();
            if (snapshot == null) return;
            if (snapshot.Ships != null)
                foreach (var ship in snapshot.Ships)
                    if (ship.IsAlive)
                        Add(ship.ShipId, false, ship.IsAlly, new Vec3(ship.X, ship.Y, ship.Z), 0f);
            if (snapshot.Obstacles != null)
                foreach (var rock in snapshot.Obstacles)
                    if (rock.IsAlive)
                        Add(rock.ObstacleId, true, false, new Vec3(rock.X, rock.Y, rock.Z), rock.RadiusKm);
        }

        private void Add(EntityId id, bool obstacle, bool ally, Vec3 world, float radius)
        {
            var spherical = MapSphericalPosition.FromOffset(world - OriginKm);
            _entries.Add(new TacticalMapEntry
            {
                Id = id, IsObstacle = obstacle, IsAlly = ally,
                WorldPositionKm = world, Position = spherical, RadiusKm = radius
            });

        }
    }
}
