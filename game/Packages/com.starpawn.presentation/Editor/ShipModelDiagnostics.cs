// Editor 诊断：确认舰模 Prefab 能否从 Resources 加载、mesh 引用是否有效、相机剔除是否正常。
// 一键重建用 Unity 原生 API 取 FBX 真实 mesh 子资产，绕开手写 fileID:4300000 约定。

using UnityEditor;
using UnityEngine;

namespace StarPawn.Presentation.Editor
{
    public static class ShipModelDiagnostics
    {
        private static readonly string[] Prefabs =
        {
            "Battle/Battleship_Flagship", "Battle/Cruiser", "Battle/Destroyer",
            "Battle/Wingman", "Battle/Escort"
        };
        private static readonly string[] Fbx =
        {
            "Assets/Game/Art/Battle/Battleship.fbx", "Assets/Game/Art/Battle/Cruiser.fbx",
            "Assets/Game/Art/Battle/Destroyer.fbx", "Assets/Game/Art/Battle/Wingman.fbx",
            "Assets/Game/Art/Battle/Escort.fbx"
        };

        [MenuItem("StarPawn/诊断舰模加载")]
        public static void Diagnose()
        {
            Debug.Log("===== 舰模诊断开始 =====");
            for (int i = 0; i < Prefabs.Length; i++)
            {
                GameObject prefab = Resources.Load<GameObject>(Prefabs[i]);
                if (prefab == null)
                {
                    Debug.LogError("[" + Prefabs[i] + "] Resources.Load 返回 null");
                    continue;
                }
                MeshFilter mf = prefab.GetComponent<MeshFilter>();
                Mesh mesh = mf != null ? mf.sharedMesh : null;
                int verts = mesh != null ? mesh.vertexCount : -1;
                Debug.Log("[" + Prefabs[i] + "] prefab=OK mesh=" + (mesh != null ? mesh.name : "NULL") +
                          " verts=" + verts + " renderer=" + (prefab.GetComponent<MeshRenderer>() != null));

                // FBX 实际 mesh 子资产 fileID（手写 Prefab 约定 4300000 是否漂移就看这里）
                Object[] sub = AssetDatabase.LoadAllAssetsAtPath(Fbx[i]);
                foreach (Object o in sub)
                {
                    if (!(o is Mesh m)) continue;
                    int fileId = 0;
                    AssetDatabase.TryGetGUIDAndLocalFileIdentifier(m, out string guid, out long localId);
                    fileId = (int)localId;
                    Debug.Log("    FBX mesh 子资产: name=" + m.name + " localFileID=" + fileId +
                              " verts=" + m.vertexCount);
                }
            }

            Camera cam = Camera.main;
            if (cam != null)
                Debug.Log("相机 cullingMask=" + cam.cullingMask + " layer31(ScopeHidden)=" +
                          ((cam.cullingMask & (1 << ShipView.ScopeHiddenLayer)) != 0) +
                          " pos=" + cam.transform.position);
            else
                Debug.LogError("Camera.main 为 null");

            Debug.Log("===== 舰模诊断结束 =====");
        }
    }
}
