// 商店领域的内存实现：只记录每种商品买过几次。
// 容量与余额校验由应用层传入当前快照；扣款、入册、回滚都在 CampaignFacade 的事务里。
using System;
using System.Collections.Generic;
using StarPawn.Fleet.Contracts;
using StarPawn.Foundation;

namespace StarPawn.Fleet.Domain
{
    public sealed class FakeShopService : IShopService
    {
        private readonly ShopDefinition _definition;
        private readonly Dictionary<string, int> _purchased =
            new Dictionary<string, int>(StringComparer.Ordinal);

        public FakeShopService(ShopDefinition definition)
        {
            if (definition == null) throw new ArgumentNullException("definition");
            _definition = definition;
        }

        public ShopView Read(int credits, int alloy, int escortStorageUsed, int escortStorageCapacity)
        {
            var items = new List<ShopItemView>();
            foreach (var item in _definition.Items ?? new ShopItemDefinition[0])
            {
                if (item == null) continue;
                string reason;
                bool canBuy = CanBuyInternal(item, credits, alloy, escortStorageUsed,
                    escortStorageCapacity, out reason);
                items.Add(new ShopItemView
                {
                    Id = item.Id,
                    Name = item.Name,
                    Description = item.Description,
                    Kind = item.Kind,
                    DefinitionId = item.DefinitionId,
                    IconId = item.IconId,
                    Credits = item.Credits,
                    Alloy = item.Alloy,
                    CanBuy = canBuy,
                    Reason = reason
                });
            }
            return new ShopView
            {
                Id = _definition.Id,
                Name = _definition.Name,
                Credits = credits,
                Alloy = alloy,
                EscortStorageUsed = escortStorageUsed,
                EscortStorageCapacity = escortStorageCapacity,
                Items = items.ToArray()
            };
        }

        public CommandResult CanBuy(string itemId, int credits, int alloy,
            int escortStorageUsed, int escortStorageCapacity,
            out ShopItemDefinition item, out string reason)
        {
            item = Find(itemId);
            reason = null;
            if (item == null)
            {
                reason = "未知商品: " + (itemId ?? "(空)");
                return CommandResult.Fail("SHOP_ITEM_UNKNOWN", reason);
            }
            if (CanBuyInternal(item, credits, alloy, escortStorageUsed, escortStorageCapacity, out reason))
                return CommandResult.Ok();
            if (string.IsNullOrEmpty(reason)) reason = "当前无法购买";
            return CommandResult.Fail(ReasonCode(item, credits, alloy, escortStorageUsed, escortStorageCapacity),
                reason);
        }

        public CommandResult ApplyPurchase(string itemId, out ShopItemDefinition item)
        {
            item = Find(itemId);
            if (item == null)
            {
                return CommandResult.Fail("SHOP_ITEM_UNKNOWN", "未知商品: " + (itemId ?? "(空)"));
            }
            int count;
            _purchased.TryGetValue(item.Id, out count);
            _purchased[item.Id] = count + 1;
            return CommandResult.Ok();
        }

        public int PurchaseCount(string itemId)
        {
            int count;
            return !string.IsNullOrEmpty(itemId) && _purchased.TryGetValue(itemId, out count) ? count : 0;
        }

        public object CaptureState()
            => new Dictionary<string, int>(_purchased, StringComparer.Ordinal);

        public void RestoreState(object state)
        {
            var snapshot = state as Dictionary<string, int>;
            _purchased.Clear();
            if (snapshot == null) return;
            foreach (var pair in snapshot) _purchased[pair.Key] = pair.Value;
        }

        private bool CanBuyInternal(ShopItemDefinition item, int credits, int alloy,
            int escortStorageUsed, int escortStorageCapacity, out string reason)
        {
            reason = null;
            if (item.Kind == ShopItemKind.EscortShip &&
                escortStorageUsed >= escortStorageCapacity)
            {
                reason = "护航舰仓储已满（" + escortStorageUsed + "/" + escortStorageCapacity +
                    "），请先升级技能树的「护航仓储」";
                return false;
            }
            if (credits < item.Credits)
            {
                reason = "信用点不足（需要 " + item.Credits + "）";
                return false;
            }
            if (alloy < item.Alloy)
            {
                reason = "合金不足（需要 " + item.Alloy + "）";
                return false;
            }
            return true;
        }

        private static string ReasonCode(ShopItemDefinition item, int credits, int alloy,
            int escortStorageUsed, int escortStorageCapacity)
        {
            if (item.Kind == ShopItemKind.EscortShip &&
                escortStorageUsed >= escortStorageCapacity)
                return "SHOP_STORAGE_FULL";
            if (credits < item.Credits) return "SHOP_CREDITS_INSUFFICIENT";
            if (alloy < item.Alloy) return "SHOP_ALLOY_INSUFFICIENT";
            return "SHOP_UNAVAILABLE";
        }

        private ShopItemDefinition Find(string itemId)
        {
            if (string.IsNullOrEmpty(itemId)) return null;
            foreach (var item in _definition.Items ?? new ShopItemDefinition[0])
                if (item != null && item.Id == itemId) return item;
            return null;
        }
    }
}
