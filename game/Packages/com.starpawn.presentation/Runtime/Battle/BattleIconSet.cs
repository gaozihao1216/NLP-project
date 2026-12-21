// 图标资产集：把正式 PNG 按语义 ID 打包成 ScriptableObject，供零场景启动自动注入。
//
// BattleIconCatalog 只有在 Register(BattleIconAsset[]) 注入了正式贴图时才画 PNG；
// 否则走 16x16 点阵占位图（FilterMode.Point 放大 → 像素点）。此前 BattleDemoLauncher.IconAssets
// 只是 Inspector 字段，AutoStart 创建的 GameObject 没挂引用，图标永远是占位点阵。
// 本类让启动器在 Inspector 没挂时从 Resources 自动加载，彻底去掉手工挂引用这一步。
//
// 资产由 Editor 菜单 StarPawn/重建图标资产 从 Art/UI/Skills/icon-map.json 生成到
// Resources/Battle/IconAssets.asset；ID 与 BattleIconIds / BattleHudData 的常量对齐。

using UnityEngine;

namespace StarPawn.Presentation
{
    [CreateAssetMenu(menuName = "StarPawn/Battle Icon Set", fileName = "IconAssets")]
    public sealed class BattleIconSet : ScriptableObject
    {
        public BattleIconAsset[] Icons;
    }
}
