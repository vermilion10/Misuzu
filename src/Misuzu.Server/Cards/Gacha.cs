using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.State;
using Common = Campus.Common.Proto.Client.Common;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Cards;

public sealed partial class Gacha(MasterStore master, ReplayStore replay, Collection collection, Random random)
{
    private const string PointTable = "GashaPoint";

    private sealed record Entry(int Weight, string? IdolCardSkinId, string? SupportCardId, IReadOnlyList<Common.Reward> Bonus, bool IsPickup, bool IsSsr);

    public GashaDrawResponse Draw(UserTransaction tx, GashaDrawRequest request)
    {
        var banner = Banner(request.GashaId, tx.Now) ?? throw GameErrorException.NotFound($"gasha {request.GashaId}");
        var button = Button(banner, request.GashaButtonId);
        if (banner.Type != GashaType.Default || request.DrawCount <= 0)
        {
            throw GameErrorException.Invalid($"gasha {request.GashaId} button {request.GashaButtonId} x{request.DrawCount}");
        }
        var rates = Rates(banner);
        var response = new GashaDrawResponse { GashaButton = Press(tx, banner.Id, button, request.DrawCount) };
        response.DrawResults.AddRange(DrawCards(tx, banner, button, rates, request.DrawCount));
        response.GashaPoint = AddPoints(tx, banner, response.DrawResults.Count);
        return response;
    }

    private Master.GashaButton Button(Common.Gasha banner, string buttonId)
    {
        return banner.GashaButtons.Any(b => b.Id == buttonId) && master.Find<Master.GashaButton>(buttonId) is { } button
            ? button
            : throw GameErrorException.Invalid($"gasha {banner.Id} button {buttonId}");
    }

    private List<GashaDrawResult> DrawCards(UserTransaction tx, Common.Gasha banner, Master.GashaButton button, DefaultGashaProbability rates, int presses)
    {
        var results = new List<GashaDrawResult>();
        var normal = Entries(rates.Probability);
        var fix = rates.FixProbability is null ? normal : Entries(rates.FixProbability);
        for (var press = 0; press < presses; press++)
        {
            for (var i = 0; i < button.RewardCount; i++)
            {
                results.Add(Provide(tx, Pick(normal)));
            }
            for (var i = 0; i < button.FixRewardCount; i++)
            {
                results.Add(Provide(tx, Pick(fix)));
            }
        }
        tx.Track(MissionType.IncrementGashaDrawCount, results.Count, [banner.Id]);
        tx.MissionRefresh = true;
        return results;
    }

    private static Common.GashaPoint? AddPoints(UserTransaction tx, Common.Gasha banner, int points)
    {
        if (banner.GashaPoint is not { } point)
        {
            return null;
        }
        var stored = Points(tx, point.GashaPointId, point.Name);
        stored.Point += points;
        tx.PutLocal(PointTable, stored, point.GashaPointId);
        return new Common.GashaPoint { GashaPointId = stored.GashaPointId, Point = stored.Point, Name = stored.Name };
    }

    public GashaGetPointExchangeResponse PointExchange(UserTransaction tx, string gashaPointId)
    {
        var response = Exchange(gashaPointId, tx.Now) ?? throw GameErrorException.NotFound($"gasha point {gashaPointId}");
        response.Point = Points(tx, gashaPointId, response.Name).Point;
        return response;
    }

    public GashaExchangePointResponse ExchangePoint(UserTransaction tx, GashaExchangePointRequest request)
    {
        var exchange = Exchange(request.GashaPointId, tx.Now) ?? throw GameErrorException.NotFound($"gasha point {request.GashaPointId}");
        var resource = exchange.ExchangeResources.FirstOrDefault(r => r.Number == request.Number) ?? throw GameErrorException.NotFound($"gasha point exchange {request.Number}");
        var now = tx.Now.ToUnixTimeMilliseconds();
        if ((resource.StartTime > 0 && now < resource.StartTime) || (resource.EndTime > 0 && now > resource.EndTime))
        {
            throw GameErrorException.Invalid($"gasha point exchange {request.Number} is closed");
        }
        var stored = Points(tx, exchange.GashaPointId, exchange.Name);
        if (stored.Point < resource.RequiredQuantity)
        {
            throw GameErrorException.Invalid($"not enough gasha points ({stored.Point}/{resource.RequiredQuantity})");
        }
        stored.Point -= resource.RequiredQuantity;
        tx.PutLocal(PointTable, stored, stored.GashaPointId);
        foreach (var reward in resource.Rewards)
        {
            if (reward.ResourceType == ResourceType.IdolCardSkin)
            {
                var skin = master.Get<Master.IdolCardSkin>(reward.ResourceId);
                if (collection.OwnsIdolCard(tx, skin.IdolCardId))
                {
                    var piece = DuplicatePieces(skin.IdolCardId);
                    Grants.Resource(tx, piece.ResourceType, piece.ResourceId, piece.Quantity);
                }
                else
                {
                    collection.GrantIdolCard(tx, skin.IdolCardId, skin.Id);
                }
            }
            else if (reward.ResourceType == ResourceType.SupportCard)
            {
                collection.GrantSupportCard(tx, reward.ResourceId);
            }
            else if (Grants.CanGrant(reward.ResourceType))
            {
                Grants.Resource(tx, reward.ResourceType, reward.ResourceId, reward.Quantity);
            }
        }
        tx.MissionRefresh = true;
        return new GashaExchangePointResponse { GashaPoint = new Common.GashaPoint { GashaPointId = stored.GashaPointId, Name = stored.Name, Point = stored.Point } };
    }

    public GashaExpirePointResponse ExpirePoints(UserTransaction tx)
    {
        var response = new GashaExpirePointResponse();
        foreach (var stored in ExpiredPoints(tx))
        {
            var points = stored.Point;
            stored.Point = 0;
            tx.PutLocal(PointTable, stored, stored.GashaPointId);
            var entry = new GashaExpirePointResponse.Types.GashaPoint { GashaPointId = stored.GashaPointId, Name = stored.Name, ExpirePoint = points };
            if (RecordedExchange(stored.GashaPointId)?.ExpireReward is { } reward && Grants.CanGrant(reward.ResourceType))
            {
                entry.Reward = new Common.Reward { ResourceType = reward.ResourceType, ResourceId = reward.ResourceId, Quantity = reward.Quantity * points };
                response.RewardResults.Add(Grants.Resource(tx, reward.ResourceType, reward.ResourceId, reward.Quantity * points));
            }
            entry.GashaBanners.AddRange(Known.Value.Values
                .Where(g => g.GashaPoint?.GashaPointId == stored.GashaPointId)
                .Select(g => new GashaExpirePointResponse.Types.GashaBanner { GashaId = g.Id, BannerAssetId = g.BannerAssetId, Order = g.Order }));
            response.GashaPoints.Add(entry);
        }
        return response;
    }

    private List<Common.GashaPoint> ExpiredPoints(UserTransaction tx)
    {
        var now = tx.Now.ToUnixTimeMilliseconds();
        var open = Banners(tx.Now).Where(g => g.GashaPoint is not null).Select(g => g.GashaPoint.GashaPointId).ToHashSet();
        return tx.AllLocal<Common.GashaPoint>(PointTable)
            .Where(p => p.Point > 0 && !open.Contains(p.GashaPointId) && RecordedExchange(p.GashaPointId) is { EndTime: > 0 } exchange && now > exchange.EndTime)
            .ToList();
    }

    private static Common.GashaPoint Points(UserTransaction tx, string gashaPointId, string name)
    {
        return tx.FindLocal<Common.GashaPoint>(PointTable, gashaPointId) ?? new Common.GashaPoint { GashaPointId = gashaPointId, Name = name };
    }

    public void Decorate(UserTransaction tx, HomeEnterResponse home)
    {
        home.Gashas.Clear();
        home.Gashas.AddRange(Banners(tx.Now));
        home.HasExpireGashaPoint = ExpiredPoints(tx).Count > 0;
        foreach (var banner in home.Gashas)
        {
            if (banner.Type == GashaType.SelectPickup)
            {
                Select(tx, banner);
            }
            if (banner.Type == GashaType.Continuous)
            {
                banner.GashaContinuous = Continuous(tx, banner.Id);
            }
            if (banner.GashaPoint is { } point)
            {
                point.Point = Points(tx, point.GashaPointId, point.Name).Point;
            }
            foreach (var state in banner.GashaButtons)
            {
                if (master.Find<Master.GashaButton>(state.Id) is { } button)
                {
                    var usage = Usage(tx, banner.Id, button.Id);
                    if (IsLimited(button.LimitType))
                    {
                        state.RemainingDrawCount = Remaining(button, usage);
                    }
                    if (IsLimited(button.DiscountLimitType))
                    {
                        state.RemainingDiscountDrawCount = RemainingDiscount(button, usage);
                    }
                }
            }
        }
    }

    private static UserGashaButton Usage(UserTransaction tx, string gashaId, string buttonId)
    {
        var usage = tx.Find<UserGashaButton>(gashaId, buttonId) ?? new UserGashaButton { GashaId = gashaId, GashaButtonId = buttonId };
        if (usage.LastDrawnTime > 0 && Counters.Day(usage.LastDrawnTime) != Counters.Day(tx.Now))
        {
            usage.TodayDrawCount = 0;
            usage.DiscountTodayDrawCount = 0;
        }
        return usage;
    }

    private static Common.GashaButton Press(UserTransaction tx, string gashaId, Master.GashaButton button, int presses)
    {
        var usage = Usage(tx, gashaId, button.Id);
        if (IsLimited(button.DiscountLimitType) && RemainingDiscount(button, usage) >= presses)
        {
            Pay(tx, button, (long)button.DiscountResourceQuantity * presses);
            usage.DiscountTodayDrawCount += presses;
            usage.DiscountTotalDrawCount += presses;
        }
        else
        {
            var remaining = Remaining(button, usage);
            if (remaining >= 0 && remaining < presses)
            {
                throw GameErrorException.Invalid($"gasha button {button.Id} has {remaining} draws left");
            }
            Pay(tx, button, (long)button.ResourceQuantity * presses);
            usage.TodayDrawCount += presses;
            usage.TotalDrawCount += presses;
        }
        usage.LastDrawnTime = tx.Now.ToUnixTimeMilliseconds();
        tx.Put(usage);
        return new Common.GashaButton { Id = button.Id, RemainingDrawCount = Remaining(button, usage), RemainingDiscountDrawCount = RemainingDiscount(button, usage) };
    }

    private static bool IsLimited(GashaLimitType type) => type is GashaLimitType.Total or GashaLimitType.Daily;

    private static int Remaining(Master.GashaButton button, UserGashaButton usage) => button.LimitType switch
    {
        GashaLimitType.Total => Math.Max(0, button.LimitCount - usage.TotalDrawCount),
        GashaLimitType.Daily => Math.Max(0, button.LimitCount - usage.TodayDrawCount),
        _ => -1,
    };

    private static int RemainingDiscount(Master.GashaButton button, UserGashaButton usage) => button.DiscountLimitType switch
    {
        GashaLimitType.Total => Math.Max(0, button.DiscountLimitCount - usage.DiscountTotalDrawCount),
        GashaLimitType.Daily => Math.Max(0, button.DiscountLimitCount - usage.DiscountTodayDrawCount),
        _ => button.Type == GashaButtonType.Dynamic ? -1 : 0,
    };

    private static void Pay(UserTransaction tx, Master.GashaButton button, long cost)
    {
        switch (button.ResourceType)
        {
            case ResourceType.JewelTotal:
                Inventory.ConsumeJewels(tx, cost);
                break;
            case ResourceType.JewelPaidOnly:
                Inventory.ConsumePaidJewels(tx, cost);
                break;
            case ResourceType.Item:
                Inventory.Consume(tx, button.ResourceId, cost);
                break;
            default:
                throw GameErrorException.Invalid($"gasha button {button.Id} costs {button.ResourceType}");
        }
    }

    private static List<Entry> Entries(GashaProbability probability)
    {
        var entries = new List<Entry>();
        foreach (var rarity in probability.IdolCardRarityProbabilities)
        {
            entries.AddRange(rarity.Probabilities.Select(p => new Entry(p.TenPermyriadProbability, p.IdolCardSkinId, null, p.Rewards, p.IsPickup, rarity.Rarity == IdolCardRarity.Ssr)));
        }
        foreach (var rarity in probability.SupportCardRarityProbabilities)
        {
            entries.AddRange(rarity.Probabilities.Select(p => new Entry(p.TenPermyriadProbability, null, p.SupportCardId, [], p.IsPickup, rarity.Rarity == SupportCardRarity.Ssr)));
        }
        return entries.Where(e => e.Weight > 0).ToList();
    }

    private Entry Pick(List<Entry> entries)
    {
        var roll = random.Next(entries.Sum(e => e.Weight));
        foreach (var entry in entries)
        {
            roll -= entry.Weight;
            if (roll < 0)
            {
                return entry;
            }
        }
        return entries[^1];
    }

    private GashaDrawResult Provide(UserTransaction tx, Entry entry)
    {
        var result = new GashaDrawResult { IsPickup = entry.IsPickup };
        if (entry.SupportCardId is { } supportCardId)
        {
            result.Result = new Common.RewardResult { ResourceType = ResourceType.SupportCard, ResourceId = supportCardId, Quantity = 1 };
            result.ProvidedResult = collection.GrantSupportCard(tx, supportCardId);
            result.ProvidedResults.Add(result.ProvidedResult.Clone());
            return result;
        }
        var skin = master.Get<Master.IdolCardSkin>(entry.IdolCardSkinId!);
        result.Result = new Common.RewardResult { ResourceType = ResourceType.IdolCardSkin, ResourceId = skin.Id, Quantity = 1 };
        if (collection.OwnsIdolCard(tx, skin.IdolCardId))
        {
            var piece = DuplicatePieces(skin.IdolCardId);
            result.ProvidedResults.Add(Grants.Resource(tx, piece.ResourceType, piece.ResourceId, piece.Quantity));
        }
        else
        {
            collection.GrantIdolCard(tx, skin.IdolCardId, skin.Id);
            result.ProvidedResults.Add(new Common.RewardResult { ResourceType = ResourceType.IdolCardSkin, ResourceId = skin.Id, Quantity = 1, AfterQuantity = 1, IsNew = true });
        }
        result.ProvidedResult = result.ProvidedResults[0].Clone();
        foreach (var bonus in entry.Bonus)
        {
            result.CardBonusRewardResults.Add(Grants.Resource(tx, bonus.ResourceType, bonus.ResourceId, bonus.Quantity));
        }
        return result;
    }

    private Common.Reward DuplicatePieces(string idolCardId)
    {
        var card = master.Get<Master.IdolCard>(idolCardId);
        var item = master.Find<Master.IdolCardPiece>(idolCardId)?.ItemId ?? "item-piece-idol_" + idolCardId["i_card-".Length..];
        var quantity = master.All<Master.IdolCardPieceQuantity>().FirstOrDefault(q => q.Rarity == card.Rarity)?.Quantity ?? 5;
        return new Common.Reward { ResourceType = ResourceType.Item, ResourceId = item, Quantity = quantity };
    }
}
