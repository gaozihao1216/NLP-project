// 商店契约：商品目录、购买视图与只记账的商店服务。
// 校验、扣费、发货由 CampaignFacade 在同一个事务里编排；商店服务不碰经济账本与舰队。
using StarPawn.Foundation;

namespace StarPawn.Fleet.Contracts
{
    public enum ShopItemKind
    {
        /// <summary>购买一艘护航舰，写入仓库。</summary>
        EscortShip = 0
    }

    public sealed class ShopItemDefinition
    {
        public string Id;
        public string Name;
        public string Description;
        public ShopItemKind Kind = ShopItemKind.EscortShip;
        /// <summary>舰船定义 ID（例如 ship.d_destroyer）。</summary>
        public string DefinitionId;
        public string IconId;
        public int Credits;
        public int Alloy;
    }

    public sealed class ShopDefinition
    {
        public string Id;
        public string Name;
        public ShopItemDefinition[] Items = new ShopItemDefinition[0];
    }

    public sealed class ShopItemView
    {
        public string Id;
        public string Name;
        public string Description;
        public ShopItemKind Kind;
        public string DefinitionId;
        public string IconId;
        public int Credits;
        public int Alloy;
        public bool CanBuy;
        public string Reason;
    }

    /// <summary>商店页视图：余额、护航舰仓储占用与商品是否可买。</summary>
    public sealed class ShopView
    {
        public string Id;
        public string Name;
        public int Credits;
        public int Alloy;
        public int EscortStorageUsed;
        public int EscortStorageCapacity;
        public ShopItemView[] Items = new ShopItemView[0];
    }

    /// <summary>商品配置来源。没有 content 目录时用内置镜像。</summary>
    public interface IShopSource
    {
        ShopDefinition Get();
    }

    /// <summary>商店服务：只记录买了什么，容量/余额校验与扣款由应用层负责。</summary>
    public interface IShopService : IStateCheckpoint
    {
        ShopView Read(int credits, int alloy, int escortStorageUsed, int escortStorageCapacity);
        CommandResult CanBuy(string itemId, int credits, int alloy,
            int escortStorageUsed, int escortStorageCapacity,
            out ShopItemDefinition item, out string reason);
        CommandResult ApplyPurchase(string itemId, out ShopItemDefinition item);
        /// <summary>某商品累计购买次数，用于生成稳定的舰船编号。</summary>
        int PurchaseCount(string itemId);
    }
}
