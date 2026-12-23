using System;
using UnityEngine;
using StarPawn.Combat.Contracts;
using EntityId = StarPawn.Foundation.EntityId;

namespace StarPawn.Presentation
{
    public class ObstacleView : MonoBehaviour
    {
        public EntityId ObstacleId { get; private set; }

        private Color _baseColor;

        public void Build(ObstacleSnapshot s)
        {
            ObstacleId = s.ObstacleId;
            gameObject.name = "Obstacle." + s.ObstacleId;

            var body = new GameObject("Body");
            body.transform.SetParent(transform, false);
            string id = s.ObstacleId.ToString();
            // BattleId 每次开局都会改变，只用稳定的石块序号和战场坐标派生形状。
            int marker = id.LastIndexOf(".rock.", StringComparison.Ordinal);
            int seed = 17;
            unchecked
            {
                foreach (char c in marker < 0 ? id : id.Substring(marker)) seed = seed * 31 + c;
                seed = ((seed * 31 + (int)(s.X * 100)) * 31 + (int)(s.Y * 100)) * 31 + (int)(s.Z * 100);
            }
            var rng = new System.Random(seed);
            _mesh = RockGeometry.Build(rng);
            body.AddComponent<MeshFilter>().sharedMesh = _mesh;
            body.transform.localRotation = Quaternion.Euler(rng.Next(360), rng.Next(360), rng.Next(360));
            _baseColor = Color.Lerp(new Color(0.39f, 0.40f, 0.43f), new Color(0.56f, 0.47f, 0.37f), (float)rng.NextDouble());
            _material = new Material(Resources.Load<Shader>("StarPawnRock") ?? Shader.Find("Standard"));
            body.AddComponent<MeshRenderer>().sharedMaterial = _material;
            Sync(s);
        }

        public void Sync(ObstacleSnapshot s)
        {
            transform.position = SimMath.ToWorld(s.X, s.Y, s.Z);
            transform.localScale = Vector3.one * Mathf.Max(0.1f, s.RadiusKm * 2f / SimMath.KmPerUnit);

            if (!s.IsAlive)
            {
                gameObject.SetActive(false);
                return;
            }
            gameObject.SetActive(true);

            if (_lastHealth != s.Health01)
            {
                _lastHealth = s.Health01;
                _material.color = Color.Lerp(Color.black, _baseColor, 0.35f + 0.65f * Mathf.Clamp01(s.Health01));
            }
        }

        private float _lastHealth = float.NaN;
        private Mesh _mesh;
        private Material _material;

        private void OnDestroy()
        {
            if (_mesh != null) Destroy(_mesh);
            if (_material != null) Destroy(_material);
        }
    }
}
