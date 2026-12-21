// Editor 菜单：从导入的战列舰 FBX 重建旗舰 Prefab 与材质。
//
// 手写 Prefab YAML 里的 FBX mesh fileID 是 ModelImporter 约定值，跨 Unity 版本可能漂移；
// 这个脚本在 Unity 内直接从 ModelImporter 取真实 mesh 子资产，保证引用正确。
// 同时把 4 张 PBR 贴图接到 Standard 材质，并建立炮口/引擎/瞄准挂点。
//
// 前置：game/Assets/Game/Art/Battle/Battleship.fbx 与 Textures/ 下 4 张贴图已存在。

using System.IO;
using UnityEditor;
using UnityEngine;

namespace StarPawn.Presentation.Editor
{
    public static class BattlePrefabBuilder
    {
        private const string FbxPath = "Assets/Game/Art/Battle/Battleship.fbx";
        private const string AlbedoPath = "Assets/Game/Art/Battle/Textures/Battleship_Albedo.png";
        private const string NormalPath = "Assets/Game/Art/Battle/Textures/Battleship_Normal.png";
        private const string MetallicPath = "Assets/Game/Art/Battle/Textures/Battleship_Metallic.png";
        private const string RoughnessPath = "Assets/Game/Art/Battle/Textures/Battleship_Roughness.png";
        private const string MatPath = "Assets/Game/Art/Battle/Materials/Battleship_Mat.mat";
        private const string PrefabPath = "Assets/Game/Resources/Battle/Battleship_Flagship.prefab";

        [MenuItem("StarPawn/重建战列舰 Prefab")]
        public static void Rebuild()
        {
            if (!File.Exists(FbxPath))
            {
                Debug.LogError("[StarPawn] 找不到 " + FbxPath);
                return;
            }

            // 材质：Standard shader + 4 张 PBR 贴图。
            Shader std = Shader.Find("Standard");
            if (std == null)
            {
                Debug.LogError("[StarPawn] 找不到 Standard shader");
                return;
            }
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(MatPath);
            if (mat == null)
            {
                mat = new Material(std) { name = "Battleship_Mat" };
                AssetDatabase.CreateAsset(mat, MatPath);
            }
            mat.shader = std;
            mat.mainTexture = AssetDatabase.LoadAssetAtPath<Texture>(AlbedoPath);
            mat.SetTexture("_BumpMap", AssetDatabase.LoadAssetAtPath<Texture>(NormalPath));
            mat.SetTexture("_MetallicGlossMap", AssetDatabase.LoadAssetAtPath<Texture>(MetallicPath));
            mat.SetTexture("_OcclusionMap", AssetDatabase.LoadAssetAtPath<Texture>(RoughnessPath));
            mat.EnableKeyword("_NORMALMAP");
            mat.EnableKeyword("_METALLICSPECGLOSSMAP");
            mat.SetFloat("_BumpScale", 0.6f);
            mat.SetFloat("_Metallic", 0.75f);
            mat.SetFloat("_Glossiness", 0.35f);
            mat.SetFloat("_OcclusionStrength", 0.6f);
            EditorUtility.SetDirty(mat);

            // 从 FBX 取真实 mesh 子资产（不依赖手写 fileID 约定）。
            Object[] sub = AssetDatabase.LoadAllAssetsAtPath(FbxPath);
            Mesh mesh = null;
            foreach (Object o in sub)
                if (o is Mesh m) { mesh = m; break; }
            if (mesh == null)
            {
                Debug.LogError("[StarPawn] FBX 未导入出 Mesh，检查 ModelImporter 设置：" + FbxPath);
                return;
            }

            GameObject root = new GameObject("Battleship_Flagship");
            MeshFilter mf = root.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;
            MeshRenderer mr = root.AddComponent<MeshRenderer>();
            mr.sharedMaterials = new[] { mat };

            // 挂点：局部坐标，舰首 +Z、上 +Y，单位 km，与 ShipView 口径一致。
            AddAnchor(root.transform, "Aim", new Vector3(0f, 0.4f, 0f));
            AddAnchor(root.transform, "Turret_Fore", new Vector3(0f, 0.5f, 2.6f));
            AddAnchor(root.transform, "Muzzle_Fore_L", new Vector3(-0.35f, 0.5f, 3.0f));
            AddAnchor(root.transform, "Muzzle_Fore_R", new Vector3(0.35f, 0.5f, 3.0f));
            AddAnchor(root.transform, "Engine_Main_L", new Vector3(-0.45f, 0f, -3.8f));
            AddAnchor(root.transform, "Engine_Main_R", new Vector3(0.45f, 0f, -3.8f));
            AddAnchor(root.transform, "Stern", new Vector3(0f, 0f, -4.0f));

            string dir = Path.GetDirectoryName(PrefabPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
            Object.DestroyImmediate(root);
            AssetDatabase.SaveAssets();
            Debug.Log("[StarPawn] 战列舰 Prefab 已重建：" + PrefabPath + "（mesh=" + mesh.name + "）");
        }

        // ---- G 级巡洋舰（ship.g_cruiser）：双尖臂+梯形凹口，1.55×1.75×6.0 ----
        private const string CruiserFbxPath = "Assets/Game/Art/Battle/Cruiser.fbx";
        private const string CruiserAlbedoPath = "Assets/Game/Art/Battle/Textures/Cruiser_Albedo.png";
        private const string CruiserNormalPath = "Assets/Game/Art/Battle/Textures/Cruiser_Normal.png";
        private const string CruiserMetallicPath = "Assets/Game/Art/Battle/Textures/Cruiser_Metallic.png";
        private const string CruiserRoughnessPath = "Assets/Game/Art/Battle/Textures/Cruiser_Roughness.png";
        private const string CruiserMatPath = "Assets/Game/Art/Battle/Materials/Cruiser_Mat.mat";
        private const string CruiserPrefabPath = "Assets/Game/Resources/Battle/Cruiser.prefab";

        [MenuItem("StarPawn/重建巡洋舰 Prefab")]
        public static void RebuildCruiser()
        {
            if (!File.Exists(CruiserFbxPath))
            {
                Debug.LogError("[StarPawn] 找不到 " + CruiserFbxPath);
                return;
            }

            Shader std = Shader.Find("Standard");
            if (std == null)
            {
                Debug.LogError("[StarPawn] 找不到 Standard shader");
                return;
            }
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(CruiserMatPath);
            if (mat == null)
            {
                mat = new Material(std) { name = "Cruiser_Mat" };
                AssetDatabase.CreateAsset(mat, CruiserMatPath);
            }
            mat.shader = std;
            mat.mainTexture = AssetDatabase.LoadAssetAtPath<Texture>(CruiserAlbedoPath);
            mat.SetTexture("_BumpMap", AssetDatabase.LoadAssetAtPath<Texture>(CruiserNormalPath));
            mat.SetTexture("_MetallicGlossMap", AssetDatabase.LoadAssetAtPath<Texture>(CruiserMetallicPath));
            mat.SetTexture("_OcclusionMap", AssetDatabase.LoadAssetAtPath<Texture>(CruiserRoughnessPath));
            mat.EnableKeyword("_NORMALMAP");
            mat.EnableKeyword("_METALLICSPECGLOSSMAP");
            mat.SetFloat("_BumpScale", 0.6f);
            mat.SetFloat("_Metallic", 0.75f);
            mat.SetFloat("_Glossiness", 0.35f);
            mat.SetFloat("_OcclusionStrength", 0.6f);
            EditorUtility.SetDirty(mat);

            Object[] sub = AssetDatabase.LoadAllAssetsAtPath(CruiserFbxPath);
            Mesh mesh = null;
            foreach (Object o in sub)
                if (o is Mesh m) { mesh = m; break; }
            if (mesh == null)
            {
                Debug.LogError("[StarPawn] FBX 未导入出 Mesh，检查 ModelImporter 设置：" + CruiserFbxPath);
                return;
            }

            GameObject root = new GameObject("Cruiser_GCruiser");
            MeshFilter mf = root.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;
            MeshRenderer mr = root.AddComponent<MeshRenderer>();
            mr.sharedMaterials = new[] { mat };

            // 挂点：局部坐标，舰首 +Z、上 +Y，单位 km；bbox 1.55×1.75×6.0（半长 3.0）
            AddAnchor(root.transform, "Aim", new Vector3(0f, 0.35f, 0f));
            AddAnchor(root.transform, "Turret_Fore", new Vector3(0f, 0.5f, 1.9f));
            AddAnchor(root.transform, "Muzzle_Fore_L", new Vector3(-0.25f, 0.5f, 2.4f));
            AddAnchor(root.transform, "Muzzle_Fore_R", new Vector3(0.25f, 0.5f, 2.4f));
            AddAnchor(root.transform, "Engine_Main_L", new Vector3(-0.4f, 0f, -2.7f));
            AddAnchor(root.transform, "Engine_Main_R", new Vector3(0.4f, 0f, -2.7f));
            AddAnchor(root.transform, "Stern", new Vector3(0f, 0f, -2.9f));

            string dir = Path.GetDirectoryName(CruiserPrefabPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            PrefabUtility.SaveAsPrefabAsset(root, CruiserPrefabPath);
            Object.DestroyImmediate(root);
            AssetDatabase.SaveAssets();
            Debug.Log("[StarPawn] 巡洋舰 Prefab 已重建：" + CruiserPrefabPath + "（mesh=" + mesh.name + "）");
        }

        // ---- D 级驱逐舰（ship.d_destroyer）：宽楔尖首，1.0×1.5×4.5 ----
        private const string DestroyerFbxPath = "Assets/Game/Art/Battle/Destroyer.fbx";
        private const string DestroyerAlbedoPath = "Assets/Game/Art/Battle/Textures/Destroyer_Albedo.png";
        private const string DestroyerNormalPath = "Assets/Game/Art/Battle/Textures/Destroyer_Normal.png";
        private const string DestroyerMetallicPath = "Assets/Game/Art/Battle/Textures/Destroyer_Metallic.png";
        private const string DestroyerRoughnessPath = "Assets/Game/Art/Battle/Textures/Destroyer_Roughness.png";
        private const string DestroyerMatPath = "Assets/Game/Art/Battle/Materials/Destroyer_Mat.mat";
        private const string DestroyerPrefabPath = "Assets/Game/Resources/Battle/Destroyer.prefab";

        [MenuItem("StarPawn/重建驱逐舰 Prefab")]
        public static void RebuildDestroyer()
        {
            if (!File.Exists(DestroyerFbxPath))
            {
                Debug.LogError("[StarPawn] 找不到 " + DestroyerFbxPath);
                return;
            }
            Shader std = Shader.Find("Standard");
            if (std == null) { Debug.LogError("[StarPawn] 找不到 Standard shader"); return; }
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(DestroyerMatPath);
            if (mat == null)
            {
                mat = new Material(std) { name = "Destroyer_Mat" };
                AssetDatabase.CreateAsset(mat, DestroyerMatPath);
            }
            mat.shader = std;
            mat.mainTexture = AssetDatabase.LoadAssetAtPath<Texture>(DestroyerAlbedoPath);
            mat.SetTexture("_BumpMap", AssetDatabase.LoadAssetAtPath<Texture>(DestroyerNormalPath));
            mat.SetTexture("_MetallicGlossMap", AssetDatabase.LoadAssetAtPath<Texture>(DestroyerMetallicPath));
            mat.SetTexture("_OcclusionMap", AssetDatabase.LoadAssetAtPath<Texture>(DestroyerRoughnessPath));
            mat.EnableKeyword("_NORMALMAP");
            mat.EnableKeyword("_METALLICSPECGLOSSMAP");
            mat.SetFloat("_BumpScale", 0.6f);
            mat.SetFloat("_Metallic", 0.75f);
            mat.SetFloat("_Glossiness", 0.35f);
            mat.SetFloat("_OcclusionStrength", 0.6f);
            EditorUtility.SetDirty(mat);

            Object[] sub = AssetDatabase.LoadAllAssetsAtPath(DestroyerFbxPath);
            Mesh mesh = null;
            foreach (Object o in sub)
                if (o is Mesh m) { mesh = m; break; }
            if (mesh == null)
            {
                Debug.LogError("[StarPawn] FBX 未导入出 Mesh，检查 ModelImporter 设置：" + DestroyerFbxPath);
                return;
            }

            GameObject root = new GameObject("Destroyer_DDestroyer");
            MeshFilter mf = root.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;
            MeshRenderer mr = root.AddComponent<MeshRenderer>();
            mr.sharedMaterials = new[] { mat };

            // 挂点：局部坐标，舰首 +Z、上 +Y，单位 km；bbox 1.3×1.5×4.5（半长 2.25）
            AddAnchor(root.transform, "Aim", new Vector3(0f, 0.3f, 0f));
            AddAnchor(root.transform, "Turret_Fore", new Vector3(0f, 0.4f, 1.4f));
            AddAnchor(root.transform, "Muzzle_Fore_L", new Vector3(-0.2f, 0.4f, 1.8f));
            AddAnchor(root.transform, "Muzzle_Fore_R", new Vector3(0.2f, 0.4f, 1.8f));
            AddAnchor(root.transform, "Engine_Main_L", new Vector3(-0.35f, 0f, -2.0f));
            AddAnchor(root.transform, "Engine_Main_R", new Vector3(0.35f, 0f, -2.0f));
            AddAnchor(root.transform, "Stern", new Vector3(0f, 0f, -2.2f));

            string dir = Path.GetDirectoryName(DestroyerPrefabPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            PrefabUtility.SaveAsPrefabAsset(root, DestroyerPrefabPath);
            Object.DestroyImmediate(root);
            AssetDatabase.SaveAssets();
            Debug.Log("[StarPawn] 驱逐舰 Prefab 已重建：" + DestroyerPrefabPath + "（mesh=" + mesh.name + "）");
        }

        // ---- 僚机 / 临时小舰（ship.u_*）：宽翼战机，整舰 4.0×0.7×3.2，运行时 ×0.2 ----
        private const string WingmanFbxPath = "Assets/Game/Art/Battle/Wingman.fbx";
        private const string WingmanAlbedoPath = "Assets/Game/Art/Battle/Textures/Wingman_Albedo.png";
        private const string WingmanNormalPath = "Assets/Game/Art/Battle/Textures/Wingman_Normal.png";
        private const string WingmanMetallicPath = "Assets/Game/Art/Battle/Textures/Wingman_Metallic.png";
        private const string WingmanRoughnessPath = "Assets/Game/Art/Battle/Textures/Wingman_Roughness.png";
        private const string WingmanMatPath = "Assets/Game/Art/Battle/Materials/Wingman_Mat.mat";
        private const string WingmanPrefabPath = "Assets/Game/Resources/Battle/Wingman.prefab";

        [MenuItem("StarPawn/重建僚机 Prefab")]
        public static void RebuildWingman()
        {
            if (!File.Exists(WingmanFbxPath))
            {
                Debug.LogError("[StarPawn] 找不到 " + WingmanFbxPath);
                return;
            }
            Shader std = Shader.Find("Standard");
            if (std == null) { Debug.LogError("[StarPawn] 找不到 Standard shader"); return; }
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(WingmanMatPath);
            if (mat == null)
            {
                mat = new Material(std) { name = "Wingman_Mat" };
                AssetDatabase.CreateAsset(mat, WingmanMatPath);
            }
            mat.shader = std;
            mat.mainTexture = AssetDatabase.LoadAssetAtPath<Texture>(WingmanAlbedoPath);
            mat.SetTexture("_BumpMap", AssetDatabase.LoadAssetAtPath<Texture>(WingmanNormalPath));
            mat.SetTexture("_MetallicGlossMap", AssetDatabase.LoadAssetAtPath<Texture>(WingmanMetallicPath));
            mat.SetTexture("_OcclusionMap", AssetDatabase.LoadAssetAtPath<Texture>(WingmanRoughnessPath));
            mat.EnableKeyword("_NORMALMAP");
            mat.EnableKeyword("_METALLICSPECGLOSSMAP");
            mat.SetFloat("_BumpScale", 0.6f);
            mat.SetFloat("_Metallic", 0.75f);
            mat.SetFloat("_Glossiness", 0.35f);
            mat.SetFloat("_OcclusionStrength", 0.6f);
            EditorUtility.SetDirty(mat);

            Object[] sub = AssetDatabase.LoadAllAssetsAtPath(WingmanFbxPath);
            Mesh mesh = null;
            foreach (Object o in sub)
                if (o is Mesh m) { mesh = m; break; }
            if (mesh == null)
            {
                Debug.LogError("[StarPawn] FBX 未导入出 Mesh：" + WingmanFbxPath);
                return;
            }

            GameObject root = new GameObject("Wingman_UWingman");
            MeshFilter mf = root.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;
            MeshRenderer mr = root.AddComponent<MeshRenderer>();
            mr.sharedMaterials = new[] { mat };

            // 挂点：整舰翼展 4.0(半2.0)、长 3.2(半1.6)、厚 0.7(半0.35)，舰首 +Z。
            AddAnchor(root.transform, "Aim", new Vector3(0f, 0.2f, 0f));
            AddAnchor(root.transform, "Turret_Fore", new Vector3(0f, 0.2f, 1.0f));
            AddAnchor(root.transform, "Muzzle_Fore_L", new Vector3(-0.3f, 0.2f, 1.3f));
            AddAnchor(root.transform, "Muzzle_Fore_R", new Vector3(0.3f, 0.2f, 1.3f));
            AddAnchor(root.transform, "Engine_Main_L", new Vector3(-0.6f, 0f, -1.4f));
            AddAnchor(root.transform, "Engine_Main_R", new Vector3(0.6f, 0f, -1.4f));
            AddAnchor(root.transform, "Stern", new Vector3(0f, 0f, -1.55f));

            string dir = Path.GetDirectoryName(WingmanPrefabPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            PrefabUtility.SaveAsPrefabAsset(root, WingmanPrefabPath);
            Object.DestroyImmediate(root);
            AssetDatabase.SaveAssets();
            Debug.Log("[StarPawn] 僚机 Prefab 已重建：" + WingmanPrefabPath + "（mesh=" + mesh.name + "）");
        }

        // ---- A 级护航舰/巡逻艇（ship.a_patrol）：0.8775×0.25×1.1948，尺寸原样 ----
        private const string EscortFbxPath = "Assets/Game/Art/Battle/Escort.fbx";
        private const string EscortAlbedoPath = "Assets/Game/Art/Battle/Textures/Escort_Albedo.png";
        private const string EscortNormalPath = "Assets/Game/Art/Battle/Textures/Escort_Normal.png";
        private const string EscortMetallicPath = "Assets/Game/Art/Battle/Textures/Escort_Metallic.png";
        private const string EscortRoughnessPath = "Assets/Game/Art/Battle/Textures/Escort_Roughness.png";
        private const string EscortMatPath = "Assets/Game/Art/Battle/Materials/Escort_Mat.mat";
        private const string EscortPrefabPath = "Assets/Game/Resources/Battle/Escort.prefab";

        [MenuItem("StarPawn/重建护航舰 Prefab")]
        public static void RebuildEscort()
        {
            if (!File.Exists(EscortFbxPath))
            {
                Debug.LogError("[StarPawn] 找不到 " + EscortFbxPath);
                return;
            }
            Shader std = Shader.Find("Standard");
            if (std == null) { Debug.LogError("[StarPawn] 找不到 Standard shader"); return; }
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(EscortMatPath);
            if (mat == null)
            {
                mat = new Material(std) { name = "Escort_Mat" };
                AssetDatabase.CreateAsset(mat, EscortMatPath);
            }
            mat.shader = std;
            mat.mainTexture = AssetDatabase.LoadAssetAtPath<Texture>(EscortAlbedoPath);
            mat.SetTexture("_BumpMap", AssetDatabase.LoadAssetAtPath<Texture>(EscortNormalPath));
            mat.SetTexture("_MetallicGlossMap", AssetDatabase.LoadAssetAtPath<Texture>(EscortMetallicPath));
            mat.SetTexture("_OcclusionMap", AssetDatabase.LoadAssetAtPath<Texture>(EscortRoughnessPath));
            mat.EnableKeyword("_NORMALMAP");
            mat.EnableKeyword("_METALLICSPECGLOSSMAP");
            mat.SetFloat("_BumpScale", 0.6f);
            mat.SetFloat("_Metallic", 0.75f);
            mat.SetFloat("_Glossiness", 0.35f);
            mat.SetFloat("_OcclusionStrength", 0.6f);
            EditorUtility.SetDirty(mat);

            Object[] sub = AssetDatabase.LoadAllAssetsAtPath(EscortFbxPath);
            Mesh mesh = null;
            foreach (Object o in sub)
                if (o is Mesh m) { mesh = m; break; }
            if (mesh == null)
            {
                Debug.LogError("[StarPawn] FBX 未导入出 Mesh：" + EscortFbxPath);
                return;
            }

            GameObject root = new GameObject("Escort_UEscort");
            MeshFilter mf = root.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;
            MeshRenderer mr = root.AddComponent<MeshRenderer>();
            mr.sharedMaterials = new[] { mat };

            // 挂点：翼展 0.8775(半0.44)、长 1.1948(半0.6)、厚 0.25(半0.125)，舰首 +Z。
            AddAnchor(root.transform, "Aim", new Vector3(0f, 0.08f, 0f));
            AddAnchor(root.transform, "Turret_Fore", new Vector3(0f, 0.1f, 0.35f));
            AddAnchor(root.transform, "Muzzle_Fore_L", new Vector3(-0.12f, 0.1f, 0.48f));
            AddAnchor(root.transform, "Muzzle_Fore_R", new Vector3(0.12f, 0.1f, 0.48f));
            AddAnchor(root.transform, "Engine_Main_L", new Vector3(-0.22f, 0f, -0.5f));
            AddAnchor(root.transform, "Engine_Main_R", new Vector3(0.22f, 0f, -0.5f));
            AddAnchor(root.transform, "Stern", new Vector3(0f, 0f, -0.58f));

            string dir = Path.GetDirectoryName(EscortPrefabPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            PrefabUtility.SaveAsPrefabAsset(root, EscortPrefabPath);
            Object.DestroyImmediate(root);
            AssetDatabase.SaveAssets();
            Debug.Log("[StarPawn] 护航舰 Prefab 已重建：" + EscortPrefabPath + "（mesh=" + mesh.name + "）");
        }

        private static void AddAnchor(Transform parent, string name, Vector3 local)
        {
            GameObject go = new GameObject("HP_" + name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = local;
        }
    }
}
