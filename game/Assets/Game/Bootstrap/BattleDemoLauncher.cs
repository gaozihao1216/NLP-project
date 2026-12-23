// 战斗 Demo 的组合根（Bootstrap 组装件，唯一允许调用 GameBootstrap 的地方）。
//
// 零场景启动：任何场景按下 Play，[RuntimeInitializeOnLoadMethod] 都会走到这里，
// 自动装配出星空、相机、HUD 与一场真实的三维战斗。不需要手摆任何物体。
// 若要一个可保存的场景文件，用 Editor 菜单 StarPawn/构建战斗沙盒场景。

using System.IO;
using UnityEngine;
using StarPawn.Application;
using StarPawn.Combat.Content;
using StarPawn.Presentation;

namespace StarPawn.Bootstrap
{
    public class BattleDemoLauncher : MonoBehaviour
    {
        // 在场景启动器 Inspector 中设置，每队 3–8 艘。
        public int EscortCount = 5;
        public bool UseFleetSandbox;
        public BattleIconAsset[] IconAssets;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AutoStart()
        {
            if (BattleSceneController.Instance != null) return;

            GameObject go = new GameObject("BattleDemo");
            go.AddComponent<BattleDemoLauncher>();
        }

        private void Awake()
        {
            // 场景内的启动器和自动启动共用同一场战斗。
            if (BattleSceneController.Instance != null) return;
            string contentRoot = FindContentRoot();
            if (contentRoot != null)
            {
                Debug.Log("[BattleDemo] 舰船配置目录: " + contentRoot);
            }
            else
            {
                Debug.LogWarning("[BattleDemo] 找不到 content/ 目录，使用内置镜像数值（调 JSON 不生效）");
            }

            // 图标：Inspector 没挂时从 Resources/Battle/IconAssets.asset 自动加载。
            // 没有这一步，零场景启动会全走 16×16 点阵占位图（像素点）。
            BattleIconAsset[] icons = IconAssets;
            if (icons == null || icons.Length == 0)
            {
                BattleIconSet set = Resources.Load<BattleIconSet>("Battle/IconAssets");
                if (set != null) icons = set.Icons;
            }

            // contentRoot 给了就必须全对：读不到/读错会抛 InvalidOperationException——
            // 这是既定决策（装配期不吞错误），别在这里 catch 成"悄悄用内置表"。
            int count = Mathf.Clamp(EscortCount, 3, 8);
            // 默认走合并后的剧情/星图流程；需要原关卡沙盒时把 UseFleetSandbox 设为 true。
            bool storyFlow = contentRoot != null && !UseFleetSandbox;
            string scenario = storyFlow || contentRoot == null ? null : BattleScenarioLoader.BorderRecon;
            CampaignFacade CreateFacade() => GameBootstrap.Create(true, contentRoot, demoSquads: scenario == null,
                escortCount: count, scenarioId: scenario, useStoryFlow: storyFlow);
            BattleSceneController.Launch(CreateFacade(), CreateFacade, icons, storyFlow);
        }

        /// <summary>
        /// 从 game/Assets 向上找仓库里的 content/（含 ships 子目录）。
        /// 找不到返回 null，走 GameBootstrap 的内置镜像分支——那是显式选择，不是兜底。
        /// </summary>
        private static string FindContentRoot()
        {
            string packaged = Path.Combine(UnityEngine.Application.streamingAssetsPath, "content");
            if (Directory.Exists(Path.Combine(packaged, "ships"))) return packaged;
            try
            {
                DirectoryInfo dir = new DirectoryInfo(UnityEngine.Application.dataPath); // <仓库>/game/Assets
                for (int i = 0; i < 6 && dir != null; i++, dir = dir.Parent)
                {
                    string candidate = Path.Combine(dir.FullName, "content");
                    if (Directory.Exists(Path.Combine(candidate, "ships"))) return candidate;
                }
            }
            catch (IOException)
            {
                // 目录枚举失败按"没找到"处理。
            }
            return null;
        }
    }
}
