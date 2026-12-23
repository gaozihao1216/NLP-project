// UnityEngine 离线编译桩（仅供 tools/BuildCheck 的 Presentation/Bootstrap 工程编译验证）。
//
// 用途：本机无 Unity 编辑器时，用真实编译检查表现层代码的类型与签名错误。
// 覆盖面 = 表现层实际用到的 API 子集，签名尽量与 Unity 2021.3 一致；
// 桩编译通过 ≠ Unity 内一定通过（尤其 Editor 脚本未覆盖），上编辑器仍需人工确认。
// 此桩绝不进入 Unity 工程，也不应被 game/ 引用。

using System;
using System.Collections.Generic;

namespace UnityEngine.Rendering
{
    public enum AmbientMode { Skybox, Trilight, Flat, Custom }
}

namespace UnityEngine
{
    // Unity 6 的 UnityEngine 自带 EntityId（Entities 包迁移进核心后新增）。
    // 桩里补上它，才能复现「using UnityEngine + StarPawn.Foundation 同时引入 EntityId 会 CS0104」——
    // 2026-12-22 实际踩过：BuildCheck 通过但 Unity 报歧义。
    public struct EntityId
    {
    }

    // ---- 数学 ----

    public struct Vector2
    {
        public float x, y;
        public Vector2(float x, float y) { this.x = x; this.y = y; }
        public static Vector2 zero => default;
        public float sqrMagnitude => x * x + y * y;
        public float magnitude => Mathf.Sqrt(sqrMagnitude);
        public Vector2 normalized => magnitude > 1e-5f ? (1f / magnitude) * this : zero;
        public static Vector2 operator +(Vector2 a, Vector2 b) => new Vector2(a.x + b.x, a.y + b.y);
        public static Vector2 operator -(Vector2 a, Vector2 b) => new Vector2(a.x - b.x, a.y - b.y);
        public static Vector2 operator *(float k, Vector2 v) => new Vector2(k * v.x, k * v.y);
        public static Vector2 operator *(Vector2 v, float k) => k * v;
    }

    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }

        public static Vector3 zero => new Vector3(0f, 0f, 0f);
        public static Vector3 one => new Vector3(1f, 1f, 1f);
        public static Vector3 up => new Vector3(0f, 1f, 0f);
        public static Vector3 forward => new Vector3(0f, 0f, 1f);
        public static Vector3 back => new Vector3(0f, 0f, -1f);
        public static Vector3 right => new Vector3(1f, 0f, 0f);
        public static Vector3 left => new Vector3(-1f, 0f, 0f);

        public float magnitude => (float)Math.Sqrt(x * x + y * y + z * z);
        public float sqrMagnitude => x * x + y * y + z * z;
        public Vector3 normalized
        {
            get
            {
                float m = magnitude;
                return m > 1e-8f ? new Vector3(x / m, y / m, z / m) : zero;
            }
        }

        public static float Dot(Vector3 a, Vector3 b) => a.x * b.x + a.y * b.y + a.z * b.z;
        public static Vector3 Cross(Vector3 a, Vector3 b) =>
            new Vector3(a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x);
        public static float Distance(Vector3 a, Vector3 b) => (a - b).magnitude;
        public static Vector3 Lerp(Vector3 a, Vector3 b, float t) =>
            new Vector3(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t);

        public static Vector3 operator +(Vector3 a, Vector3 b) => new Vector3(a.x + b.x, a.y + b.y, a.z + b.z);
        public static Vector3 operator -(Vector3 a, Vector3 b) => new Vector3(a.x - b.x, a.y - b.y, a.z - b.z);
        public static Vector3 operator -(Vector3 a) => new Vector3(-a.x, -a.y, -a.z);
        public static Vector3 operator *(Vector3 a, float d) => new Vector3(a.x * d, a.y * d, a.z * d);
        public static Vector3 operator *(float d, Vector3 a) => a * d;
        public static Vector3 operator /(Vector3 a, float d) => new Vector3(a.x / d, a.y / d, a.z / d);
    }

    public struct Bounds
    {
        public Vector3 center { get; set; }
        public Vector3 size { get; set; }
        public Vector3 extents => size * 0.5f;
        public Vector3 min => center - extents;
        public Vector3 max => center + extents;
        public Bounds(Vector3 center, Vector3 size) { this.center = center; this.size = size; }
        public void Encapsulate(Bounds other) { }
    }

    public struct Quaternion
    {
        public float x, y, z, w;
        public static Quaternion identity => new Quaternion { x = 0f, y = 0f, z = 0f, w = 1f };

        public static Quaternion Euler(float pitch, float yaw, float roll)
        {
            double pr = pitch * Math.PI / 180.0, yr = yaw * Math.PI / 180.0, rr = roll * Math.PI / 180.0;
            double cy = Math.Cos(yr * 0.5), sy = Math.Sin(yr * 0.5);
            double cp = Math.Cos(pr * 0.5), sp = Math.Sin(pr * 0.5);
            double cr = Math.Cos(rr * 0.5), sr = Math.Sin(rr * 0.5);
            return new Quaternion
            {
                w = (float)(cy * cp * cr + sy * sp * sr),
                x = (float)(sy * cp * cr - cy * sp * sr),
                y = (float)(cy * cp * sr + sy * sp * cr),
                z = (float)(cy * sp * cr - sy * cp * sr)
            };
        }

        /// <summary>把 (0,0,1) 旋转到 from→to 的最短弧（近似实现，仅编译验证用）。</summary>
        public static Quaternion FromToRotation(Vector3 fromDirection, Vector3 toDirection)
        {
            Vector3 f = fromDirection.normalized, t = toDirection.normalized;
            float d = Vector3.Dot(f, t);
            if (d >= 0.9999f) return identity;
            Vector3 axis = Vector3.Cross(f, t);
            if (axis.sqrMagnitude < 1e-8f) axis = Vector3.up;
            float angle = (float)Math.Acos(Math.Min(1f, Math.Max(-1f, d))) * 57.29578f;
            return AngleAxis(angle, axis);
        }

        public static Quaternion Inverse(Quaternion q)
        {
            return new Quaternion { x = -q.x, y = -q.y, z = -q.z, w = q.w };
        }

        public static Quaternion AngleAxis(float degrees, Vector3 axis)
        {
            double r = degrees * Math.PI / 180.0;
            double half = r * 0.5;
            axis = axis.normalized;
            return new Quaternion
            {
                w = (float)Math.Cos(half),
                x = (float)(axis.x * Math.Sin(half)),
                y = (float)(axis.y * Math.Sin(half)),
                z = (float)(axis.z * Math.Sin(half))
            };
        }

        public static Vector3 operator *(Quaternion q, Vector3 v)
        {
            // 四元数旋转公式。
            float ix = q.w * v.x + q.y * v.z - q.z * v.y;
            float iy = q.w * v.y + q.z * v.x - q.x * v.z;
            float iz = q.w * v.z + q.x * v.y - q.y * v.x;
            float iw = -(q.x * v.x + q.y * v.y + q.z * v.z);
            return new Vector3(
                ix * q.w + iw * -q.x + iy * -q.z - iz * -q.y,
                iy * q.w + iw * -q.y + iz * -q.x - ix * -q.z,
                iz * q.w + iw * -q.z + ix * -q.y - iy * -q.x);
        }
    }

    public struct Color
    {
        public float r, g, b, a;
        public Color(float r, float g, float b) : this(r, g, b, 1f) { }
        public Color(float r, float g, float b, float a) { this.r = r; this.g = g; this.b = b; this.a = a; }

        public static Color white => new Color(1f, 1f, 1f, 1f);
        public static Color black => new Color(0f, 0f, 0f, 1f);
        public static Color clear => new Color(0f, 0f, 0f, 0f);
        public static Color red => new Color(1f, 0f, 0f, 1f);
        public static Color green => new Color(0f, 1f, 0f, 1f);
        public static Color blue => new Color(0f, 0f, 1f, 1f);
        public static Color yellow => new Color(1f, 0.92f, 0.016f, 1f);
        public static Color gray => new Color(0.5f, 0.5f, 0.5f, 1f);

        public static Color Lerp(Color a, Color b, float t) => new Color(
            a.r + (b.r - a.r) * t,
            a.g + (b.g - a.g) * t,
            a.b + (b.b - a.b) * t,
            a.a + (b.a - a.a) * t);

        public static Color operator *(Color c, float s) => new Color(c.r * s, c.g * s, c.b * s, c.a);
    }

    public struct Color32
    {
        public static implicit operator Color32(Color c)
        {
            byte Channel(float v) => (byte)Mathf.RoundToInt(Mathf.Clamp01(v) * 255);
            return new Color32(Channel(c.r), Channel(c.g), Channel(c.b), Channel(c.a));
        }
        public byte r, g, b, a;
        public Color32(byte r, byte g, byte b, byte a) { this.r = r; this.g = g; this.b = b; this.a = a; }
    }

    public struct Rect
    {
        public float x, y, width, height;
        public Rect(float x, float y, float width, float height)
        {
            this.x = x; this.y = y; this.width = width; this.height = height;
        }
        public float xMax { get => x + width; set => width = value - x; }
        public Vector2 center => new Vector2(x + width * 0.5f, y + height * 0.5f);
        public float yMax => y + height;
        public bool Contains(Vector2 point)
        {
            return point.x >= x && point.y >= y && point.x < x + width && point.y < y + height;
        }
    }

    public static class Mathf
    {
        public const float Deg2Rad = 0.0174532924f;
        public const float Rad2Deg = 57.29578f;

        public static float Clamp(float v, float min, float max) => v < min ? min : (v > max ? max : v);
        public static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);
        public static int Clamp(int v, int min, int max) => v < min ? min : (v > max ? max : v);
        public static int FloorToInt(float v) => (int)Math.Floor(v);
        public static int CeilToInt(float v) => (int)Math.Ceiling(v);
        public static float Ceil(float v) => (float)Math.Ceiling(v);
        public static float Exp(float v) => (float)Math.Exp(v);
        public static float Atan2(float y, float x) => (float)Math.Atan2(y, x);
        public static int RoundToInt(float v) => (int)Math.Round(v);
        public static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);
        public static float Min(float a, float b) => a < b ? a : b;
        public static float Max(float a, float b) => a > b ? a : b;
        public static int Min(int a, int b) => a < b ? a : b;
        public static int Max(int a, int b) => a > b ? a : b;
        public static float Abs(float v) => Math.Abs(v);
        public static float Sin(float v) => (float)Math.Sin(v);
        public static float Cos(float v) => (float)Math.Cos(v);
        public static float Pow(float v, float p) => (float)Math.Pow(v, p);
        public static float Sqrt(float v) => (float)Math.Sqrt(v);
        public static bool Approximately(float a, float b) => Math.Abs(a - b) < 1e-6f;
    }

    public enum EventType
    {
        MouseDown = 0, MouseUp = 1, MouseMove = 2, MouseDrag = 3,
        KeyDown = 4, KeyUp = 5, ScrollWheel = 6, Repaint = 7, Layout = 8,
        DragUpdated = 9, DragPerform = 10, Ignore = 11, Used = 12,
        ValidateCommand = 13, ExecuteCommand = 14, ContextClick = 16,
        MouseEnterWindow = 20, MouseLeaveWindow = 21
    }

    public class Event
    {
        public KeyCode keyCode { get; set; }
        public static Event current { get; set; } = new Event();
        public EventType type { get; set; } = EventType.Repaint;
        public Vector2 mousePosition { get; set; }
        public Vector2 delta { get; set; }
        public int button { get; set; }
        public void Use() { }
    }

    public static class Time
    {
        public static float fixedDeltaTime { get; set; } = 0.02f;
        public static float deltaTime { get; set; } = 0.016f;
        public static float time { get; set; }
        public static float unscaledTime { get; set; }
        public static float realtimeSinceStartup { get; set; }
    }

    // ---- 对象模型 ----

    public class Object
    {
        public static T[] FindObjectsByType<T>() where T : Object => Array.Empty<T>();
        public string name { get; set; }
        public static void Destroy(Object obj) { }
        public static void Destroy(Object obj, float t) { }
        public static void DestroyImmediate(Object obj) { }
        public static void DontDestroyOnLoad(Object obj) { }
        public static T Instantiate<T>(T original, Transform parent, bool worldPositionStays) where T : Object => null;
        public static T Instantiate<T>(T original, Transform parent) where T : Object => null;
    }

    // ScriptableObject：图标集等资产用 Resources.Load<T> 加载，编译桩只需类型存在。
    public class ScriptableObject : Object
    {
        public static T CreateInstance<T>() where T : ScriptableObject, new() => new T();
    }

    [AttributeUsage(AttributeTargets.Class)]
    public sealed class CreateAssetMenuAttribute : Attribute
    {
        public string menuName;
        public string fileName;
        public int order;
    }

    // 资源加载：表现层用 Resources.Load 取舰船 Prefab（零场景启动无 Inspector 可挂引用）。
    public static class Resources
    {
        public static T Load<T>(string path) where T : Object => null;
        public static Object Load(string path, Type systemTypeInstance) => null;
    }

    public class Component : Object
    {
        public GameObject gameObject { get; internal set; }
        public Transform transform { get; internal set; }

        public T[] GetComponentsInChildren<T>(bool includeInactive) where T : Component => new T[0];
        public T GetComponent<T>() where T : Component => null;
        public T GetComponentInChildren<T>() where T : Component => null;
    }

    public class Behaviour : Component
    {
        public bool enabled { get; set; }
    }

    public class MonoBehaviour : Behaviour
    {
        public void StartCoroutine(object routine) { }
    }

    public class GameObject : Object
    {
        public GameObject(string name) { this.name = name; }

        public Transform transform { get; internal set; }
        public string tag { get; set; }
        public int layer { get; set; }
        public bool activeSelf { get; internal set; } = true;

        public void SetActive(bool value) { activeSelf = value; }
        public T AddComponent<T>() where T : Component, new()
        {
            T c = new T();
            c.gameObject = this;
            c.transform = this.transform;
            return c;
        }
        public T GetComponent<T>() where T : Component => null;
        public T GetComponentInChildren<T>() where T : Component => null;
        public T[] GetComponentsInChildren<T>(bool includeInactive) where T : Component => new T[0];
        public T[] GetComponentsInChildren<T>() where T : Component => new T[0];

        public static GameObject CreatePrimitive(PrimitiveType type) => new GameObject(type.ToString());
    }

    public enum PrimitiveType { Sphere, Capsule, Cylinder, Cube, Plane, Quad }

    public class Transform : Component
    {
        public Vector3 position { get; set; }
        public Quaternion rotation { get; set; }
        public Vector3 localPosition { get; set; }
        public Quaternion localRotation { get; set; }
        public Vector3 localScale { get; set; }
        public Transform parent { get; internal set; }
        public Vector3 forward => rotation * Vector3.forward;
        public Vector3 right => rotation * new Vector3(1f, 0f, 0f);
        public Vector3 up => rotation * new Vector3(0f, 1f, 0f);

        public void SetParent(Transform parent, bool worldPositionStays) { this.parent = parent; }
        public void SetParent(Transform parent) { this.parent = parent; }
        public void LookAt(Vector3 worldPosition) { }
        public Vector3 InverseTransformPoint(Vector3 position) => position - this.position;
        public Vector3 TransformPoint(Vector3 position) => position + this.position;
        public int childCount => 0;
        public Transform GetChild(int index) => null;
    }

    // ---- 渲染 ----

    public class Renderer : Component
    {
        public bool enabled { get; set; } = true;
        public Material material { get; set; }
        public Material sharedMaterial { get; set; }
        public Bounds bounds { get; set; }
    }

    public class MeshRenderer : Renderer { }

    // 动态网格：BattleFx 每帧重建加色四边形用（签名对齐 Unity 2021.3 / 6）。
    public class Mesh : Object
    {
        public void Clear() { }
        public void MarkDynamic() { }
        public void SetNormals(List<Vector3> normals) { }
        public void SetVertices(List<Vector3> inVertices) { }
        public void SetUVs(int channel, List<Vector2> uvs) { }
        public void SetColors(List<Color> inColors) { }
        public void SetTriangles(List<int> triangles, int submesh) { }
        public void RecalculateBounds() { }
    }

    public class MeshFilter : Component
    {
        public Mesh mesh { get; set; }
        public Mesh sharedMesh { get; set; }
    }

    public class LineRenderer : Renderer
    {
        public bool useWorldSpace { get; set; }
        public bool loop { get; set; }
        public float widthMultiplier { get; set; }
        public int positionCount { get; set; }
        public void SetPosition(int index, Vector3 position) { }
    }

    public class Collider : Behaviour { }
    public class BoxCollider : Collider { }
    public class SphereCollider : Collider { }
    public class CapsuleCollider : Collider { }

    public enum LightType { Point, Directional, Spot }

    public enum LightRenderMode { Auto, ForcePixel, ForceVertex }
    public enum LightShadows { None, Hard, Soft }
    public class Light : Behaviour
    {
        public int cullingMask { get; set; } = -1;
        public LightRenderMode renderMode { get; set; }
        public LightShadows shadows { get; set; }
        public LightType type { get; set; }
        public Color color { get; set; }
        public float intensity { get; set; }
        public float range { get; set; }
    }

    public enum CameraClearFlags { Skybox, SolidColor, Depth, Nothing }

    public class Camera : Behaviour
    {
        public Rect rect { get; set; }
        public float depth { get; set; }
        public int cullingMask { get; set; }
        public CameraClearFlags clearFlags { get; set; }
        public Color backgroundColor { get; set; }
        public float fieldOfView { get; set; }
        public float nearClipPlane { get; set; }
        public float farClipPlane { get; set; }
        public float aspect { get; set; }

        public static Camera main => null;
        public Vector3 WorldToScreenPoint(Vector3 world) => new Vector3(0f, 0f, 0f);
        public Ray ScreenPointToRay(Vector3 screenPos) =>
            new Ray { origin = new Vector3(0f, 0f, 0f), direction = Vector3.forward };
    }

    public struct Ray
    {
        public Vector3 origin;
        public Vector3 direction;
    }

    public class Shader : Object
    {
        public static Shader Find(string name) => null;
    }

    public class Texture : Object { }

    public enum TextureFormat { RGBA32, ARGB32, RGB24 }
    public enum TextureWrapMode { Repeat, Clamp, Mirror }
    public enum FilterMode { Point, Bilinear, Trilinear }

    public class Texture2D : Texture
    {
        private Color32[] _pixels;
        public static Texture2D whiteTexture => null;
        public int width { get; }
        public int height { get; }
        public Texture2D(int width, int height, TextureFormat format, bool mipmap)
        {
            this.width = width; this.height = height;
            _pixels = new Color32[width * height];
        }
        public TextureWrapMode wrapMode { get; set; }
        public FilterMode filterMode { get; set; }
        public void SetPixels32(Color32[] pixels) { _pixels = pixels; }
        public Color32[] GetPixels32() { return _pixels ?? new Color32[0]; }
        public void SetPixel(int x, int y, Color color) { }
        public void Apply() { }
        public void Apply(bool updateMipmaps, bool makeNoLongerReadable) { }
    }

    public class Material : Object
    {
        public Material(Shader shader) { }
        public Color color { get; set; }
        public Texture mainTexture { get; set; }
        public void SetColor(string name, Color value) { }
        public void SetFloat(string name, float value) { }
        public void SetTexture(string name, Texture value) { }
    }

    public static class RenderSettings
    {
        public static Light sun { get; set; }
        public static Rendering.AmbientMode ambientMode { get; set; }
        public static float reflectionIntensity { get; set; }
        public static Material skybox { get; set; }
        public static Color ambientLight { get; set; }
        public static bool fog { get; set; }
    }

    // ---- 输入（Unity 里在 InputLegacyModule；桩合并进一个程序集，仅供编译验证） ----

    public enum KeyCode
    {
        None, Space, Return, Escape, Tab,
        W, A, S, D, Q, E, R, F, G, T, X, Z, C, V, B, N, H,
        F1, F2, F3, F4, M,
        Alpha0, Alpha1, Alpha2, Alpha3, Alpha4,
        Mouse0, Mouse1,
        UpArrow, DownArrow, LeftArrow, RightArrow,
        LeftShift, LeftControl
    }

    public enum CursorLockMode { None, Locked, Confined }

    public static class Cursor
    {
        public static CursorLockMode lockState { get; set; }
        public static bool visible { get; set; }
    }

    public static class Input
    {
        public static Vector2 mouseScrollDelta { get; set; }
        public static Vector3 mousePosition { get; set; }
        public static bool GetKey(KeyCode key) => false;
        public static bool GetKeyDown(KeyCode key) => false;
        public static bool GetKeyUp(KeyCode key) => false;
        public static bool GetMouseButton(int button) => false;
        public static bool GetMouseButtonDown(int button) => false;
        public static bool GetMouseButtonUp(int button) => false;
        public static float GetAxis(string axisName) => 0f;
    }

    // ---- GUI（Unity 里在 IMGUIModule；桩合并） ----

    public enum TextAnchor
    {
        UpperLeft, UpperCenter, UpperRight,
        MiddleLeft, MiddleCenter, MiddleRight,
        LowerLeft, LowerCenter, LowerRight
    }

    /// <summary>IMGUI 状态：背景贴图与文字颜色，签名与 Unity 一致。</summary>
    public class GUIStyleState
    {
        public Color textColor { get; set; } = Color.white;
        public Texture2D background { get; set; }
    }

    /// <summary>IMGUI 样式。桩覆盖表现层实际用到的成员（对齐、字号、换行、三种状态）。</summary>
    public enum ScaleMode { StretchToFill, ScaleAndCrop, ScaleToFit }
    public enum TextClipping { Overflow, Clip }
    public struct Matrix4x4 { }
    public static class GUIUtility
    {
        public static void RotateAroundPivot(float angle, Vector2 pivot) { }
    }
    public class GUIContent
    {
        public static readonly GUIContent none = new GUIContent("");
        public string text;
        public GUIContent(string text) { this.text = text; }
    }
    public class GUIStyle
    {
        public TextClipping clipping { get; set; }
        public float CalcHeight(GUIContent content, float width) => fontSize + 4;
        public TextAnchor alignment { get; set; } = TextAnchor.UpperLeft;
        public int fontSize { get; set; } = 12;
        public bool wordWrap { get; set; } = false;
        public GUIStyleState normal { get; set; } = new GUIStyleState();
        public GUIStyleState hover { get; set; } = new GUIStyleState();
        public GUIStyleState active { get; set; } = new GUIStyleState();
        public GUIStyle() { }
        public GUIStyle(GUIStyle other)
        {
            if (other != null)
            {
                alignment = other.alignment;
                fontSize = other.fontSize;
                wordWrap = other.wordWrap;
                CopyState(other.normal, normal);
                CopyState(other.hover, hover);
                CopyState(other.active, active);
            }
        }

        private static void CopyState(GUIStyleState from, GUIStyleState to)
        {
            if (from == null || to == null) return;
            to.textColor = from.textColor;
            to.background = from.background;
        }
    }

    public class GUISkin
    {
        public GUIStyle label { get; set; } = new GUIStyle();
        public GUIStyle box { get; set; } = new GUIStyle();
        public GUIStyle button { get; set; } = new GUIStyle();
    }

    public static class GUI
    {
        public static bool enabled { get; set; } = true;
        public static Matrix4x4 matrix { get; set; }
        public static bool Button(Rect rect, GUIContent content, GUIStyle style) => false;
        public static void Label(Rect rect, GUIContent content, GUIStyle style) { }
        public static void DrawTexture(Rect rect, Texture image, ScaleMode mode) { }
        public static void DrawTexture(Rect rect, Texture image, ScaleMode mode, bool alphaBlend,
            float imageAspect, Color color, float borderWidth, float borderRadius) { }
        public static Color color { get; set; } = Color.white;
        public static Color backgroundColor { get; set; } = Color.white;
        public static GUISkin skin { get; set; } = new GUISkin();
        public static void BeginGroup(Rect position) { }
        public static void EndGroup() { }
        public static bool Button(Rect rect, string text) => false;
        public static bool Button(Rect rect, string text, GUIStyle style) => false;
        public static void Box(Rect rect, string text) { }
        public static void Box(Rect rect, string text, GUIStyle style) { }
        public static void Label(Rect rect, string text) { }
        public static void Label(Rect rect, string text, GUIStyle style) { }
        public static void DrawTexture(Rect rect, Texture2D image) { }
        public static void DrawTextureWithTexCoords(Rect rect, Texture image, Rect textureCoordinates) { }
        public static Vector2 BeginScrollView(Rect position, Vector2 scrollPosition, Rect viewRect) => scrollPosition;
        public static void EndScrollView() { }
    }

    public static class Screen
    {
        public static int width { get; set; } = 1280;
        public static int height { get; set; } = 720;
    }

    // ---- 其它 ----

    public static class Debug
    {
        public static void Log(object message) { }
        public static void LogWarning(object message) { }
        public static void LogError(object message) { }
    }

    public static class Application
    {
        public static string streamingAssetsPath => "";
        public static string dataPath { get; set; } = "";
        public static bool isEditor { get; set; }
    }

    public enum RuntimeInitializeLoadType
    {
        AfterAssembliesLoaded,
        BeforeSceneLoad,
        AfterSceneLoad
    }

    [AttributeUsage(AttributeTargets.Method)]
    public sealed class RuntimeInitializeOnLoadMethodAttribute : Attribute
    {
        public RuntimeInitializeOnLoadMethodAttribute() { }
        public RuntimeInitializeOnLoadMethodAttribute(RuntimeInitializeLoadType loadType) { }
    }
}
