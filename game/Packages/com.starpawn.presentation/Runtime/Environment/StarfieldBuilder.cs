// 战斗环境只绘制当前战斗的数据。无星点配置时保留深空底色。
using System;
using StarPawn.Combat.Contracts;
using UnityEngine;
using System.Collections.Generic;
using UnityEngine.Rendering;

namespace StarPawn.Presentation
{
    public static class StarfieldBuilder
    {
        private static readonly Dictionary<Light, int> SceneLights = new Dictionary<Light, int>();
        private static Light _previousSun;
        private static AmbientMode _previousAmbientMode;
        private static Color _previousAmbient;
        private static float _previousReflection;
        private static bool _lightingActive;

        // 只排除照到战舰默认层的其他平行光，保留场景其他层、局部灯和特效。
        private static void BeginLighting()
        {
            if (_lightingActive) return;
            _lightingActive = true;
            _previousSun = RenderSettings.sun;
            _previousAmbientMode = RenderSettings.ambientMode;
            _previousAmbient = RenderSettings.ambientLight;
            _previousReflection = RenderSettings.reflectionIntensity;
            foreach (var light in UnityEngine.Object.FindObjectsByType<Light>())
            {
                if (Array.IndexOf(Suns, light) >= 0 || !light.enabled || light.type != LightType.Directional ||
                    (light.cullingMask & 1) == 0) continue;
                SceneLights.Add(light, light.cullingMask);
                light.cullingMask &= ~1;
            }
            RenderSettings.ambientMode = AmbientMode.Flat;
        }

        public static void EndLighting()
        {
            if (!_lightingActive) return;
            foreach (var pair in SceneLights)
                if (pair.Key != null) pair.Key.cullingMask = pair.Value;
            SceneLights.Clear();
            foreach (var sun in Suns) if (sun != null) sun.enabled = false;
            RenderSettings.sun = _previousSun;
            RenderSettings.ambientMode = _previousAmbientMode;
            RenderSettings.ambientLight = _previousAmbient;
            RenderSettings.reflectionIntensity = _previousReflection;
            _lightingActive = false;
        }

        // 场景级重载时重复 Build：先回收旧纹理/材质/太阳光，避免显存泄漏与光照叠加。
        private static Texture2D _cachedSky;
        private static Color32[] _basePixels;
        private static Material _cachedSkybox;
        private static readonly Light[] Suns = new Light[StarPawn.Foundation.StellarLighting.MaxSources];

        public static void Build()
        {
            EndLighting();
            if (_cachedSkybox != null) UnityEngine.Object.Destroy(_cachedSkybox);
            if (_cachedSky != null) UnityEngine.Object.Destroy(_cachedSky);
            foreach (var sun in Suns) if (sun != null) UnityEngine.Object.Destroy(sun.gameObject);

            Texture2D sky = MakeStarTexture(2048, 1024);
            _cachedSky = sky;

            Shader shader = Resources.Load<Shader>("StarPawnSkybox");
            if (shader == null) shader = Shader.Find("Skybox/Panoramic");
            if (shader != null)
            {
                Material mat = new Material(shader);
                mat.mainTexture = sky;
                RenderSettings.skybox = mat;
                _cachedSkybox = mat;
            }
            else
            {
                Debug.LogWarning("找不到天空盒着色器，星空退化为纯色背景");
            }

            RenderSettings.fog = false;

            for (int i = 0; i < Suns.Length; i++)
            {
                var light = new GameObject("StellarLight." + i).AddComponent<Light>();
                light.type = LightType.Directional;
                light.renderMode = LightRenderMode.ForcePixel;
                light.enabled = false;
                Suns[i] = light;
            }
        }

        private static void SetSun(BattleStartSpec spec)
        {
            if (Suns[0] == null) return;
            var lighting = spec.Lighting;
            int count = lighting.Sources.Count;
            float total = 2.2f * Mathf.Sqrt(spec.Starlight01 / 0.75f);
            Light strongest = Suns[0];
            for (int i = 0; i < Suns.Length; i++)
            {
                var light = Suns[i];
                light.enabled = i < count || i == 0;
                light.shadows = LightShadows.None;
                if (!light.enabled) continue;
                if (count == 0)
                {
                    light.color = new Color(1f, 0.96f, 0.88f);
                    light.intensity = 1.05f;
                    light.transform.rotation = Quaternion.Euler(35f, 305f, 0f);
                    break;
                }
                var star = lighting.Sources[i];
                light.color = PrimaryTint(star.Warmth);
                light.intensity = total * lighting.Weight(i);
                light.transform.rotation = Quaternion.FromToRotation(Vector3.forward,
                    SimMath.ToWorldDir(-BattleStartSpec.DirectionTo(star)));
                if (light.intensity > strongest.intensity) strongest = light;
            }
            strongest.shadows = LightShadows.Soft;
            RenderSettings.sun = strongest;
        }

        public static Color PrimaryTint(float warmth)
        {
            // 以凯拉为中性参照。低温主星呈橙红，高温主星呈蓝白。
            Color neutral = Color.Lerp(Color.white, StellarTint(0.604f), 0.38f);
            return warmth > 0.604f
                ? Color.Lerp(neutral, new Color(1f, 0.43f, 0.23f), (warmth - 0.604f) / 0.396f)
                : Color.Lerp(neutral, new Color(0.53f, 0.73f, 1f), (0.604f - warmth) / 0.604f);
        }

        // 背光侧补光、反射和天幕底色只参与渲染。每次开战重新赋值，避免跨星系串色。
        private static void SetBackdrop(string systemId)
        {
            Color ambient, horizon;
            float reflection;
            switch (systemId)
            {
                case "sys.zhongzhou": // 星门低角度琥珀光，冷青色阴影
                    ambient = new Color(0.26f, 0.34f, 0.38f);
                    horizon = new Color(0.15f, 0.068f, 0.035f);
                    reflection = 0.30f;
                    break;
                case "sys.luoxia": // 矿簇的暖色反射
                    ambient = new Color(0.43f, 0.33f, 0.28f);
                    horizon = new Color(0.17f, 0.059f, 0.083f);
                    reflection = 0.45f;
                    break;
                case "sys.huiyu": // 红矮星下方补光，保留残骸暗部轮廓
                    ambient = new Color(0.52f, 0.435f, 0.55f);
                    horizon = new Color(0.11f, 0.026f, 0.045f);
                    reflection = 0.20f;
                    break;
                case "sys.beicang": // 冷白高位强光
                    ambient = new Color(0.29f, 0.37f, 0.49f);
                    horizon = new Color(0.035f, 0.095f, 0.18f);
                    reflection = 0.44f;
                    break;
                case "sys.luanliu": // 碎片场的蓝紫色散射光
                    ambient = new Color(0.46f, 0.40f, 0.61f);
                    horizon = new Color(0.118f, 0.044f, 0.20f);
                    reflection = 0.27f;
                    break;
                default:
                    ambient = new Color(0.32f, 0.36f, 0.46f);
                    horizon = DefaultHorizon;
                    reflection = 0.34f;
                    break;
            }
            RenderSettings.ambientLight = ambient;
            RenderSettings.reflectionIntensity = reflection;
            if (_cachedSky != null) FillBackdrop(_cachedSky.width, _cachedSky.height, horizon);
        }

        public static Color StellarTint(float warmth) =>
            Color.Lerp(new Color(0.52f, 0.76f, 1f), new Color(1f, 0.68f, 0.36f), warmth);

        // 观察点在战场中心。只取方向，避免将光分尺度的坐标放进 Unity 场景。
        public static void ApplyEnvironment(BattleStartSpec spec)
        {
            BeginLighting();
            SetBackdrop(spec.TargetSystemId.ToString());
            SetSun(spec);
            Debug.Log($"[BattleLight] scenario={spec.ScenarioId} layout={spec.BattlefieldLayout} system={spec.TargetSystemId} " +
                $"primary={spec.PrimaryStar?.Id.ToString() ?? "legacy"} stars={spec.BackgroundStars?.Length ?? 0} " +
                $"light={spec.Starlight01:0.000} sources={spec.Lighting.Sources.Count} flux={spec.Lighting.IrradianceWm2:0.0}");
            PaintSky(spec.BackgroundStars, spec);
        }

        public static void SetSystemStars(BattleStar[] stars) => PaintSky(stars, null);

        private static void PaintSky(BattleStar[] stars, BattleStartSpec spec)
        {
            if (_cachedSky == null || _basePixels == null) return;
            int w = _cachedSky.width, h = _cachedSky.height;
            // 每次从原始天空开始，切换星系时不残留上一场的亮星。
            _cachedSky.SetPixels32(_basePixels);
            for (int i = 0; i < (stars?.Length ?? 0); i++)
            {
                if (spec != null && stars[i].Body != null && spec.Lighting.Includes(stars[i].Body.Slot)) continue;
                var star = stars[i];
                Vec3 p = star.OffsetKm;
                double horizontal = Math.Sqrt((double)p.X * p.X + (double)p.Z * p.Z);
                if (horizontal == 0 && p.Y == 0) continue;
                // Unity Skybox/Panoramic 的经纬投影，+Y 为北极。
                double u = 0.5 - Math.Atan2(p.Z, p.X) / (2 * Math.PI);
                double v = 0.5 + Math.Atan2(p.Y, horizontal) / Math.PI;
                int x = (int)(w * u), y = Math.Min(h - 1, (int)(h * v));
                Color tint = StellarTint(star.Warmth);
                for (int dy = -2; dy <= 2; dy++)
                for (int dx = -2; dx <= 2; dx++)
                {
                    int py = y + dy, px = (x + dx + w) % w;
                    if (py < 0 || py >= h) continue;
                    Color32 back = _basePixels[py * w + px];
                    float gain = (0.55f + star.Brightness) * (float)Math.Exp(-0.85 * (dx * dx + dy * dy));
                    _cachedSky.SetPixel(px, py, new Color(back.r / 255f + gain * tint.r,
                        back.g / 255f + gain * tint.g, back.b / 255f + gain * tint.b));
                }
            }
            for (int i = 0; i < (spec?.Lighting.Sources.Count ?? 0); i++)
                PaintSource(spec.Lighting.Sources[i], spec.Starlight01 * spec.Lighting.Weight(i), w, h);
            _cachedSky.Apply();
        }

        private static void PaintSource(StarPawn.Foundation.StellarBody primary, float intensity, int w, int h)
        {
            Vec3 dir = BattleStartSpec.DirectionTo(primary);
            Color tint = PrimaryTint(primary.Warmth);
            double latitude = Math.Asin(Math.Max(-1, Math.Min(1, dir.Y)));
            double longitude = Math.Atan2(dir.Z, dir.X);
            double radius = primary.AngularRadiusRad;
            // 角半径不足一个纹素时仍保留光晕，避免遥远的高温主星落在像素之间消失。
            double glowRadius = Math.Max(radius, Math.PI / h);
            double reach = Math.Min(Math.PI, glowRadius * 19);
            double minCosine = Math.Cos(reach);
            // 按像素对应的空间方向计算夹角，避免高纬度变形和经度接缝。
            for (int y = 0; y < h; y++)
            {
                double lat = ((y + 0.5) / h - 0.5) * Math.PI;
                if (Math.Abs(lat - latitude) > reach) continue;
                double a = Math.Sin(lat) * Math.Sin(latitude);
                double b = Math.Cos(lat) * Math.Cos(latitude);
                for (int x = 0; x < w; x++)
                {
                    double lon = (0.5 - (x + 0.5) / w) * 2 * Math.PI;
                    double cosine = a + b * Math.Cos(lon - longitude);
                    if (cosine < minCosine) continue;
                    double angle = Math.Acos(Math.Max(-1, Math.Min(1, cosine)));
                    double r = angle / glowRadius;
                    float gain = angle <= radius ? 1.05f + 0.25f * intensity :
                        (0.33f + 0.56f * intensity) * (float)(
                        0.91 * Math.Exp((1 - r) * 0.72) + 0.28 * Math.Exp((1 - r) * 0.18));
                    var back = _basePixels[y * w + x];
                    _cachedSky.SetPixel(x, y, new Color(back.r / 255f + tint.r * gain,
                        back.g / 255f + tint.g * gain, back.b / 255f + tint.b * gain));
                }
            }
        }

        private static readonly Color DefaultHorizon = new Color(0.052f, 0.036f, 0.105f);

        private static Texture2D MakeStarTexture(int width, int height)
        {
            var tex = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            _basePixels = new Color32[width * height];
            FillBackdrop(width, height, DefaultHorizon);
            tex.SetPixels32(_basePixels);
            tex.Apply();
            return tex;
        }

        private static void FillBackdrop(int width, int height, Color horizon)
        {
            for (int y = 0; y < height; y++)
            {
                float v = (float)y / height;
                var color = ToByte(Color.Lerp(horizon,
                    new Color(0.009f, 0.012f, 0.033f), v));
                for (int x = 0; x < width; x++) _basePixels[y * width + x] = color;
            }
        }

        private static Color32 ToByte(Color c)
        {
            return new Color32(
                (byte)(Mathf.Clamp01(c.r) * 255f),
                (byte)(Mathf.Clamp01(c.g) * 255f),
                (byte)(Mathf.Clamp01(c.b) * 255f),
                255);
        }
    }
}
