using System.Collections.Generic;
using UnityEngine;
using Random = System.Random;

namespace StarPawn.Presentation
{
    internal static class RockGeometry
    {
        // 共享三级细分二十面体。每块只对 642 个不同的方向采样一次。
        private static readonly List<Vector3> Directions = new List<Vector3>();
        private static readonly List<int> Faces = new List<int>();
        private static readonly List<int> Indices = new List<int>();

        static RockGeometry()
        {
            const float t = 1.618034f;
            foreach (var v in new[] {
                new Vector3(-1,t,0), new Vector3(1,t,0), new Vector3(-1,-t,0), new Vector3(1,-t,0),
                new Vector3(0,-1,t), new Vector3(0,1,t), new Vector3(0,-1,-t), new Vector3(0,1,-t),
                new Vector3(t,0,-1), new Vector3(t,0,1), new Vector3(-t,0,-1), new Vector3(-t,0,1) })
                Directions.Add(v.normalized);
            int[] baseFaces = { 0,11,5, 0,5,1, 0,1,7, 0,7,10, 0,10,11, 1,5,9, 5,11,4, 11,10,2,
                10,7,6, 7,1,8, 3,9,4, 3,4,2, 3,2,6, 3,6,8, 3,8,9, 4,9,5, 2,4,11, 6,2,10, 8,6,7, 9,8,1 };
            var edges = new Dictionary<(int,int),int>();
            int Mid(int a, int b)
            {
                var key = a < b ? (a,b) : (b,a);
                if (edges.TryGetValue(key, out int m)) return m;
                m = Directions.Count;
                Directions.Add((Directions[a] + Directions[b]).normalized);
                return edges[key] = m;
            }
            void Split(int a, int b, int c, int depth)
            {
                if (depth == 0) { Faces.Add(a); Faces.Add(b); Faces.Add(c); return; }
                int ab = Mid(a,b), bc = Mid(b,c), ca = Mid(c,a);
                Split(a,ab,ca,depth-1); Split(ab,b,bc,depth-1);
                Split(ca,bc,c,depth-1); Split(ab,bc,ca,depth-1);
            }
            for (int i = 0; i < baseFaces.Length; i += 3)
                Split(baseFaces[i], baseFaces[i+1], baseFaces[i+2], 3);
            for (int i = 0; i < Faces.Count; i++) Indices.Add(i);
        }

        public static Mesh Build(Random random)
        {
            float Unit() => (float)random.NextDouble();
            Vector3 Axis() => new Vector3(Unit()-.5f, Unit()-.5f, Unit()-.5f).normalized;
            int roll = random.Next(100);
            string kind = roll < 35 ? "Block" : roll < 60 ? "Oval" : roll < 75 ? "Long" :
                roll < 90 ? "Slab" : "Cluster";
            var axes = new Vector3(1, .88f + .1f * Unit(), .94f);
            switch (kind)
            {
                case "Long": axes = new Vector3(1.10f, .76f, .80f); break;
                case "Slab": axes = new Vector3(1.04f, .69f, 1.01f); break;
                case "Oval": axes = new Vector3(1.04f, .93f, .86f); break;
            }
            var planes = new Vector3[kind == "Block" ? 12 : kind == "Oval" ? 2 : 6];
            for (int i = 0; i < planes.Length; i++)
                planes[i] = Axis() * (1f / ((kind == "Block" ? .8f : .87f) + .1f * Unit()));
            var ridge = Axis();
            var pit = Axis();
            var lobe = new Vector3(.85f, .4f * Unit(), .5f).normalized;
            var points = new Vector3[Directions.Count];
            var smooth = new Vector3[points.Length];
            var shades = new float[points.Length];
            for (int i = 0; i < points.Length; i++)
            {
                var d = Directions[i];
                float r = .98f + .078f * Mathf.Sin(5 * Vector3.Dot(d,ridge)) +
                    .042f * Mathf.Sin(11 * Vector3.Dot(d,pit) + 4 * d.x);
                if (kind == "Cluster")
                    r = .77f + .30f * Mathf.Abs(Vector3.Dot(d,lobe)) + .085f * Mathf.Sin(d.z * 8 + d.y * 5);
                foreach (var plane in planes)
                {
                    float dot = Vector3.Dot(d,plane);
                    if (dot * r > 1) r = 1 / dot;
                }
                float crater = Mathf.Clamp01((Vector3.Dot(d,pit) - .935f) / .065f);
                float grain = Unit() - .5f;
                r += grain * .055f - .115f * crater * crater;
                var pos = new Vector3(d.x * axes.x, d.y * axes.y, d.z * axes.z) * r;
                // 根节点按直径缩放。限制相对球形碰撞半径的偏差。
                points[i] = pos.normalized * (.5f * Mathf.Clamp(pos.magnitude, .68f, 1.09f));
                shades[i] = .97f + .28f * grain - .42f * crater;
            }
            var flat = new Vector3[Faces.Count / 3];
            for (int i = 0; i < Faces.Count; i += 3)
            {
                int a = Faces[i], b = Faces[i+1], c = Faces[i+2];
                var n = Vector3.Cross(points[b]-points[a],points[c]-points[a]);
                flat[i/3] = n.normalized;
                smooth[a] += n; smooth[b] += n; smooth[c] += n;
            }
            var vertices = new List<Vector3>(Faces.Count);
            var normals = new List<Vector3>(Faces.Count);
            var colors = new List<Color>(Faces.Count);
            float hard = kind == "Block" ? .81f : kind == "Oval" ? .28f : .58f;
            for (int i = 0; i < Faces.Count; i++)
            {
                int j = Faces[i];
                vertices.Add(points[j]);
                normals.Add((flat[i/3] * hard + smooth[j].normalized * (1-hard)).normalized);
                colors.Add(new Color(shades[j], shades[j], shades[j]));
            }
            var mesh = new Mesh { name = "Rock." + kind };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetColors(colors);
            mesh.SetTriangles(Indices, 0);
            return mesh;
        }
    }
}
