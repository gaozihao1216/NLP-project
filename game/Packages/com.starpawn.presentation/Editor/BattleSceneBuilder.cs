// Editor 菜单：一键生成可保存的战斗沙盒场景。
//
// 场景内容只有一个 BattleDemo 对象（挂 BattleDemoLauncher）——
// 其余一切（相机、星空、View）都在运行时程序化构建，场景文件因此始终极薄。
// 不手写场景 YAML，避免 .meta/GUID 配对问题。

using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using StarPawn.Bootstrap;

namespace StarPawn.Presentation.Editor
{
    public static class BattleSceneBuilder
    {
        [MenuItem("StarPawn/构建战斗沙盒场景")]
        public static void Build() => BuildScene("Assets/Game/Scenes/BattleSandbox.unity", true);

        [MenuItem("StarPawn/构建边境侦察场景")]
        public static void BuildBorderRecon() => BuildScene("Assets/Game/Scenes/BorderRecon.unity", false);

        private static void BuildScene(string scenePath, bool sandbox)
        {
            NewSceneSetup setup = NewSceneSetup.EmptyScene;
            var scene = EditorSceneManager.NewScene(setup, NewSceneMode.Single);

            GameObject go = new GameObject("BattleDemo");
            go.AddComponent<BattleDemoLauncher>().UseFleetSandbox = sandbox;

            string dir = Path.GetDirectoryName(scenePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

            EditorSceneManager.SaveScene(scene, scenePath);
            Debug.Log("[StarPawn] 战斗场景已保存：" + scenePath +
                "。打开它按 Play 即可开战；不保存场景直接在任何空场景按 Play 也一样。");
        }
    }
}
