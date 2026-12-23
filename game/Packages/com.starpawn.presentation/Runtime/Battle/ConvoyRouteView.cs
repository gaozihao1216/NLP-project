// 3D 世界里的护航航线虚线。航线是静态的：开战时按航点生成一串短线，
// 不占用 Update；地图打开 / 回到剧情时随 BattleViews 根节点一起隐藏。

using System.Collections.Generic;
using UnityEngine;
using StarPawn.Combat.Contracts;
using StarPawn.Foundation;

namespace StarPawn.Presentation
{
    public readonly struct RouteDashSegment
    {
        public readonly Vec3 A;
        public readonly Vec3 B;
        public RouteDashSegment(Vec3 a, Vec3 b) { A = a; B = b; }
    }

    /// <summary>航线虚线切分（纯函数，供 3D 视图与测试共用）。</summary>
    public static class ConvoyRouteGeometry
    {
        public const float DashLengthKm = 4f;
        public const float GapLengthKm = 3f;

        public static List<RouteDashSegment> BuildDashes(BattleRoute route,
            float dashKm = DashLengthKm, float gapKm = GapLengthKm)
        {
            var result = new List<RouteDashSegment>();
            if (route == null || route.Waypoints == null || route.Waypoints.Length < 2) return result;
            float dash = dashKm > 0.01f ? dashKm : 0.01f;
            float gap = gapKm > 0f ? gapKm : 0f;
            float stride = dash + gap;
            for (int i = 0; i < route.Waypoints.Length - 1; i++)
            {
                Vec3 a = route.Waypoints[i];
                Vec3 b = route.Waypoints[i + 1];
                float length = Vec3.Distance(a, b);
                if (length < 1e-4f) continue;
                Vec3 dir = (b - a) / length;
                for (float start = 0f; start < length - 1e-4f; start += stride)
                {
                    float end = Mathf.Min(length, start + dash);
                    result.Add(new RouteDashSegment(a + dir * start, a + dir * end));
                }
            }
            return result;
        }
    }

    public sealed class ConvoyRouteView : MonoBehaviour
    {
        private readonly List<GameObject> _parts = new List<GameObject>();
        private readonly List<Material> _materials = new List<Material>();
        public int DashCount { get; private set; }

        public void Build(BattleStartSpec spec)
        {
            Clear();
            var route = spec != null && spec.Objective != null ? spec.Objective.Route : null;
            if (route == null || route.Waypoints == null || route.Waypoints.Length < 2) return;

            Material dashMaterial = MakeMaterial(new Color(0.42f, 0.86f, 1f, 1f));
            var dashes = ConvoyRouteGeometry.BuildDashes(route);
            for (int i = 0; i < dashes.Count; i++)
                CreateLine("RouteDash", new[] { dashes[i].A, dashes[i].B }, false, 0.16f, dashMaterial);
            DashCount = dashes.Count;

            CreateRing("RouteStart", route.Waypoints[0], 2.4f,
                MakeMaterial(new Color(0.35f, 1f, 0.55f, 1f)));
            CreateRing("RouteDestination", route.Waypoints[route.Waypoints.Length - 1], 3.2f,
                MakeMaterial(new Color(1f, 0.76f, 0.28f, 1f)));
            gameObject.SetActive(true);
        }

        public void Clear()
        {
            for (int i = 0; i < _parts.Count; i++)
                if (_parts[i] != null) Destroy(_parts[i]);
            _parts.Clear();
            for (int i = 0; i < _materials.Count; i++)
                if (_materials[i] != null) Destroy(_materials[i]);
            _materials.Clear();
            DashCount = 0;
        }

        public void SetVisible(bool visible)
        {
            if (gameObject.activeSelf != visible) gameObject.SetActive(visible);
        }

        private Material MakeMaterial(Color color)
        {
            Shader shader = Resources.Load<Shader>("StarPawnUnlit");
            if (shader == null) shader = Shader.Find("Unlit/Color");
            if (shader == null) shader = Shader.Find("Sprites/Default");
            if (shader == null)
            {
                Debug.LogWarning("[ConvoyRoute] 找不到无光照线条着色器，航线虚线不可见");
                return null;
            }
            var material = new Material(shader);
            material.color = color;
            _materials.Add(material);
            return material;
        }

        private void CreateLine(string name, Vec3[] points, bool loop, float width, Material material)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            var line = go.AddComponent<LineRenderer>();
            line.sharedMaterial = material;
            line.useWorldSpace = true;
            line.loop = loop;
            line.widthMultiplier = width;
            line.positionCount = points.Length;
            for (int i = 0; i < points.Length; i++)
                line.SetPosition(i, SimMath.ToWorld(points[i]));
            _parts.Add(go);
        }

        private void CreateRing(string name, Vec3 centerKm, float radiusKm, Material material)
        {
            const int segments = 32;
            var points = new Vec3[segments];
            for (int i = 0; i < segments; i++)
            {
                double angle = i * 2.0 * System.Math.PI / segments;
                points[i] = centerKm + new Vec3(
                    (float)System.Math.Cos(angle) * radiusKm,
                    0f,
                    (float)System.Math.Sin(angle) * radiusKm);
            }
            CreateLine(name, points, true, 0.22f, material);
        }

        private void OnDestroy()
        {
            Clear();
        }
    }
}
