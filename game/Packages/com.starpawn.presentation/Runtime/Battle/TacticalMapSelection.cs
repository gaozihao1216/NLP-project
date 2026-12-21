using System;
using StarPawn.Combat.Contracts;

namespace StarPawn.Presentation
{
    /// <summary>第一条有限红线为位置约束，第二条射线确定其上的最近点。</summary>
    public sealed class TacticalMapSelection
    {
        public Vec3 Start { get; private set; }
        public Vec3 Direction { get; private set; }
        public float Length { get; private set; }

        public bool Begin(Vec3 origin, Vec3 direction, Vec3 center, float radius)
        {
            if (direction.Length < 1e-6f) return false;
            direction = direction.Normalized;
            Vec3 offset = origin - center;
            float projection = Vec3.Dot(offset, direction);
            float discriminant = projection * projection - offset.SqrLength + radius * radius;
            if (discriminant <= 0f) return false;
            float half = (float)Math.Sqrt(discriminant);
            float near = Math.Max(0f, -projection - half), far = -projection + half;
            if (far <= near) return false;
            Start = origin + direction * near;
            Direction = direction;
            Length = far - near;
            return true;
        }

        public bool ClosestPoint(Vec3 origin, Vec3 direction, out Vec3 point)
        {
            point = Start;
            if (direction.Length < 1e-6f) return false;
            direction = direction.Normalized;
            float dot = Vec3.Dot(Direction, direction);
            float denominator = 1f - dot * dot;
            if (denominator < 1e-5f) return false;
            Vec3 offset = Start - origin;
            float along = (dot * Vec3.Dot(direction, offset) - Vec3.Dot(Direction, offset)) / denominator;
            along = Math.Max(0f, Math.Min(Length, along));
            point = Start + Direction * along;
            return Vec3.Dot(point - origin, direction) > 0f;
        }
    }
}
