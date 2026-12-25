using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.Cards;
using Misuzu.Server.State;
using Common = Campus.Common.Proto.Client.Common;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Daily;

public sealed class Shop(MasterStore master, ReplayStore replay, Collection collection, Missions missions)
{
    private static readonly ShopType[] Tabs = [ShopType.Jewel, ShopType.Pass, ShopType.Pack, ShopType.Costume];

    public ShopTopResponse Top(UserTransaction tx)
    {
        var response = new ShopTopResponse();
        foreach (var shop in master.All<Master.Shop>().Where(s => Tabs.Contains(s.Type)).OrderBy(s => s.Order))
        {
            var tab = new ShopTopResponse.Types.Shop { Id = shop.Id };
            tab.ShopItems.AddRange(Items(tx, shop.Id));
            response.ShopList.Add(tab);
            response.ShopItemList.AddRange(tab.ShopItems.Select(i => i.Clone()));
        }
        if (replay.Find("/client.api.Shop/Top") is ShopTopResponse recorded)
        {
            response.CoinGashaNoti = recorded.CoinGashaNoti;
            response.TicketExchangeNoti = recorded.TicketExchangeNoti;
        }
        return response;
    }

    public ShopListItemsResponse List(UserTransaction tx, string shopId)
    {
        var response = new ShopListItemsResponse();
        response.List.AddRange(Items(tx, shopId));
        foreach (var item in response.List.Where(i => tx.Find<UserShopItem>(i.Id) is null))
        {
            tx.Put(new UserShopItem { ShopItemId = item.Id });
        }
        return response;
    }

    public ShopPurchaseResponse Purchase(UserTransaction tx, string shopItemId)
    {
        var item = Available(tx, shopItemId);
        if (item.ShopProductId.Length > 0)
        {
            throw GameErrorException.Invalid($"shop item {item.Id} is not sold for jewels");
        }
        Inventory.ConsumePaidJewels(tx, item.PaidOnlyJewelQuantity);
        Inventory.ConsumeJewels(tx, item.TotalJewelQuantity);
        if (item.ConsumptionResourceQuantity > 0)
        {
            if (item.ConsumptionResourceType != ResourceType.Item)
            {
                throw GameErrorException.Invalid($"shop currency {item.ConsumptionResourceType} is not supported");
            }
            Inventory.Consume(tx, item.ConsumptionResourceId, item.ConsumptionResourceQuantity);
        }
        var response = new ShopPurchaseResponse();
        response.RewardResults.AddRange(Deliver(tx, item));
        return response;
    }

    public static ShopCheckPurchaseJewelResponse RefusePayment() => new() { ExceedMaxJewelQuantity = true };

    public static GameErrorException PaymentRefused(string call)
    {
        return new GameErrorException(ErrorCode.ShopExceedPurchaseLimitOnRegisterPurchase, $"{call}: real-money purchases are not available", "");
    }

    public static GameErrorException RecoveryRefused()
    {
        return new GameErrorException(ErrorCode.PurchaseRecoverFailed, "RecoverPurchaseJewel: purchases cannot be recovered here", "continue_toast", "このサーバーでは購入を復元できません");
    }

    public string PremiumPassState(UserTransaction tx)
    {
        return MissingPasses(tx).Any() ? "locked" : OnSalePasses(tx).Any() ? "unlocked" : "none";
    }

    public void GrantPremiumPass(UserTransaction tx)
    {
        var passes = MissingPasses(tx).ToList();
        if (passes.Count == 0)
        {
            throw GameErrorException.Invalid("no premium pass to unlock right now");
        }
        passes.ForEach(item => Deliver(tx, item));
    }

    private IEnumerable<Master.ShopItem> MissingPasses(UserTransaction tx)
    {
        return OnSalePasses(tx).Where(i => i.Rewards.Any(r => r.ResourceType == ResourceType.MissionPassPremiumPass && tx.Find<UserMissionPass>(r.ResourceId) is not { HasPremiumPass: true }));
    }

    private IEnumerable<Master.ShopItem> OnSalePasses(UserTransaction tx)
    {
        return master.All<Master.ShopItem>().Where(i => i.Rewards.Any(r => r.ResourceType == ResourceType.MissionPassPremiumPass) && Listed(tx, i));
    }

    private List<Common.RewardResult> Deliver(UserTransaction tx, Master.ShopItem item)
    {
        var results = new List<Common.RewardResult>();
        foreach (var reward in item.Rewards)
        {
            switch (reward.ResourceType)
            {
                case ResourceType.SupportCard:
                    for (var i = 0; i < Math.Max(1, reward.Quantity); i++)
                    {
                        results.Add(collection.GrantSupportCard(tx, reward.ResourceId));
                    }
                    break;
                case ResourceType.IdolCardSkin:
                {
                    var owned = tx.Find<UserIdolCardSkin>(reward.ResourceId) is not null;
                    collection.GrantSkin(tx, reward.ResourceId);
                    results.Add(Single(reward, owned));
                    break;
                }
                case ResourceType.Costume or ResourceType.CostumeHead:
                {
                    var head = reward.ResourceType == ResourceType.CostumeHead;
                    var owned = head ? tx.Find<UserCostumeHead>(reward.ResourceId) is not null : tx.Find<UserCostume>(reward.ResourceId) is not null;
                    Collection.GrantCostume(tx, head ? "" : reward.ResourceId, head ? reward.ResourceId : "");
                    results.Add(Single(reward, owned));
                    break;
                }
                case ResourceType.MeishiBaseAsset:
                {
                    var owned = tx.Find<UserMeishiBaseAsset>(reward.ResourceId) is not null;
                    if (!owned)
                    {
                        tx.Put(new UserMeishiBaseAsset { MeishiBaseAssetId = reward.ResourceId });
                    }
                    results.Add(Single(reward, owned));
                    break;
                }
                case ResourceType.MeishiIllustrationAsset:
                {
                    var owned = tx.Find<UserMeishiIllustrationAsset>(reward.ResourceId) is not null;
                    if (!owned)
                    {
                        tx.Put(new UserMeishiIllustrationAsset { MeishiIllustrationAssetId = reward.ResourceId });
                    }
                    results.Add(Single(reward, owned));
                    break;
                }
                case ResourceType.MissionPassPremiumPass:
                {
                    var pass = tx.Find<UserMissionPass>(reward.ResourceId) ?? new UserMissionPass { MissionPassId = reward.ResourceId };
                    var owned = pass.HasPremiumPass;
                    pass.HasPremiumPass = true;
                    tx.Put(pass);
                    results.Add(Single(reward, owned));
                    break;
                }
                default:
                    results.Add(missions.GrantReward(tx, reward));
                    break;
            }
        }
        var row = tx.Find<UserShopItem>(item.Id) ?? new UserShopItem { ShopItemId = item.Id };
        row.PurchasedCount = Count(tx, item) + 1;
        row.LastPurchaseTime = tx.Now.ToUnixTimeMilliseconds();
        tx.Put(row);
        tx.MissionRefresh = true;
        return results;
    }

    private static Common.RewardResult Single(Common.Reward reward, bool owned)
    {
        return new Common.RewardResult { ResourceType = reward.ResourceType, ResourceId = reward.ResourceId, Quantity = 1, BeforeQuantity = owned ? 1 : 0, AfterQuantity = 1, IsNew = !owned };
    }

    private Master.ShopItem Available(UserTransaction tx, string shopItemId)
    {
        var item = master.Find<Master.ShopItem>(shopItemId) ?? throw GameErrorException.NotFound($"shop item {shopItemId}");
        if (!Listed(tx, item) || !Conditions.Met(tx, master, item.UnlockConditionSetId))
        {
            throw GameErrorException.Invalid($"shop item {item.Id} is not on sale");
        }
        if (item.PurchaseLimit > 0 && Count(tx, item) >= item.PurchaseLimit)
        {
            throw GameErrorException.Invalid($"shop item {item.Id} is sold out");
        }
        return item;
    }

    private IEnumerable<ShopItem> Items(UserTransaction tx, string shopId)
    {
        return master.All<Master.ShopItem>().Where(i => i.ShopId == shopId && Listed(tx, i)).OrderBy(i => i.Id, StringComparer.Ordinal).Select(i => View(tx, i));
    }

    private bool Listed(UserTransaction tx, Master.ShopItem item)
    {
        var now = tx.Now.ToUnixTimeMilliseconds();
        return item.StartTime <= now && (item.EndTime == 0 || now <= item.EndTime) && Conditions.Met(tx, master, item.ViewConditionSetId);
    }

    private ShopItem View(UserTransaction tx, Master.ShopItem item)
    {
        var view = new ShopItem
        {
            ShopId = item.ShopId,
            Id = item.Id,
            PurchasedCount = (int)Count(tx, item),
            Unlocked = Conditions.Met(tx, master, item.UnlockConditionSetId),
            Noti = tx.Find<UserShopItem>(item.Id) is null,
            EndTime = item.EndTime,
            NextResetTime = Resets.Repeats(item.ResetTimingType) ? Resets.Next(item.ResetTimingType, tx.Now) : 0,
            Order = item.Order,
        };
        view.LabelTypes.AddRange(item.LabelTypes);
        return view;
    }

    private static long Count(UserTransaction tx, Master.ShopItem item)
    {
        return tx.Find<UserShopItem>(item.Id) is { } row && Resets.Period(item.ResetTimingType, DateTimeOffset.FromUnixTimeMilliseconds(row.LastPurchaseTime)) == Resets.Period(item.ResetTimingType, tx.Now)
            ? row.PurchasedCount
            : 0;
    }
}
