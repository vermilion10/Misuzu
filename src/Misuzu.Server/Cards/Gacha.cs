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

    private sealed record Entry(int Weight, string? IdolCardSkinId, string? SupportCardId, IReadOnlyList<Common.Reward> Pieces, bool IsPickup, bool IsSsr);

    public DefaultGashaProbability? Probability(string gashaId)
    {
        return (replay.FindExact("/client.api.Gasha/GetProbability", new GashaGetProbabilityRequest { GashaId = gashaId }) as GashaGetProbabilityResponse)?.Probability;
    }

    public Common.Gasha? Banner(string gashaId)
    {
        return (replay.Find("/client.api.Home/Enter") as HomeEnterResponse)?.Gashas.FirstOrDefault(g => g.Id == gashaId);
    }

    public GashaDrawResponse Draw(UserTransaction tx, GashaDrawRequest request)
    {
        var banner = Banner(request.GashaId) ?? throw GameErrorException.NotFound($"gasha {request.GashaId}");
        var probability = Probability(request.GashaId) ?? throw GameErrorException.Invalid($"gasha {request.GashaId} has no recorded rates");
        var button = master.Find<Master.GashaButton>(request.GashaButtonId);
        if (button is null || banner.GashaButtons.All(b => b.Id != button.Id) || request.DrawCount <= 0)
        {
            throw GameErrorException.Invalid($"gasha {request.GashaId} button {request.GashaButtonId} x{request.DrawCount}");
        }
        var state = Press(tx, banner.Id, button, request.DrawCount);

        var response = new GashaDrawResponse();
        var normal = Entries(probability.Probability);
        var fix = probability.FixProbability is null ? normal : Entries(probability.FixProbability);
        for (var press = 0; press < request.DrawCount; press++)
        {
            for (var i = 0; i < button.RewardCount; i++)
            {
                response.DrawResults.Add(Provide(tx, Pick(normal)));
            }
            for (var i = 0; i < button.FixRewardCount; i++)
            {
                response.DrawResults.Add(Provide(tx, Pick(fix)));
            }
        }

        response.GashaButton = state;

        if (banner.GashaPoint is { } point)
        {
            var stored = tx.FindLocal<Common.GashaPoint>(PointTable, point.GashaPointId) ?? new Common.GashaPoint { GashaPointId = point.GashaPointId, Name = point.Name, Point = point.Point };
            stored.Point += response.DrawResults.Count;
            tx.PutLocal(PointTable, stored, point.GashaPointId);
            response.GashaPoint = new Common.GashaPoint { GashaPointId = stored.GashaPointId, Point = stored.Point, Name = stored.Name };
        }
        tx.Track(MissionType.IncrementGashaDrawCount, response.DrawResults.Count, [request.GashaId]);
        tx.MissionRefresh = true;
        return response;
    }

    public GashaGetPointExchangeResponse PointExchange(UserTransaction tx, string gashaPointId)
    {
        var response = RecordedExchange(gashaPointId)?.Clone() ?? throw GameErrorException.NotFound($"gasha point {gashaPointId}");
        response.Point = Points(tx, response).Point;
        response.CommonResponse = null;
        return response;
    }

    public GashaExchangePointResponse ExchangePoint(UserTransaction tx, GashaExchangePointRequest request)
    {
        var exchange = RecordedExchange(request.GashaPointId) ?? throw GameErrorException.NotFound($"gasha point {request.GashaPointId}");
        var resource = exchange.ExchangeResources.FirstOrDefault(r => r.Number == request.Number) ?? throw GameErrorException.NotFound($"gasha point exchange {request.Number}");
        var now = tx.Now.ToUnixTimeMilliseconds();
        if ((resource.StartTime > 0 && now < resource.StartTime) || (resource.EndTime > 0 && now > resource.EndTime))
        {
            throw GameErrorException.Invalid($"gasha point exchange {request.Number} is closed");
        }
        var stored = Points(tx, exchange);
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
                if (!collection.OwnsIdolCard(tx, skin.IdolCardId))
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
        var now = tx.Now.ToUnixTimeMilliseconds();
        foreach (var exchange in replay.All("/client.api.Gasha/GetPointExchange").OfType<GashaGetPointExchangeResponse>().GroupBy(e => e.GashaPointId).Select(g => g.Last()))
        {
            if (exchange.EndTime == 0 || now <= exchange.EndTime || tx.FindLocal<Common.GashaPoint>(PointTable, exchange.GashaPointId) is not { Point: > 0 } stored)
            {
                continue;
            }
            var points = stored.Point;
            stored.Point = 0;
            tx.PutLocal(PointTable, stored, stored.GashaPointId);
            var entry = new GashaExpirePointResponse.Types.GashaPoint { GashaPointId = exchange.GashaPointId, Name = exchange.Name, ExpirePoint = points };
            if (exchange.ExpireReward is { } reward && Grants.CanGrant(reward.ResourceType))
            {
                entry.Reward = new Common.Reward { ResourceType = reward.ResourceType, ResourceId = reward.ResourceId, Quantity = reward.Quantity * points };
                response.RewardResults.Add(Grants.Resource(tx, reward.ResourceType, reward.ResourceId, reward.Quantity * points));
            }
            response.GashaPoints.Add(entry);
        }
        return response;
    }

    private GashaGetPointExchangeResponse? RecordedExchange(string gashaPointId)
    {
        return replay.All("/client.api.Gasha/GetPointExchange").OfType<GashaGetPointExchangeResponse>().LastOrDefault(e => e.GashaPointId == gashaPointId);
    }

    private Common.GashaPoint Points(UserTransaction tx, GashaGetPointExchangeResponse exchange)
    {
        return tx.FindLocal<Common.GashaPoint>(PointTable, exchange.GashaPointId)
            ?? new Common.GashaPoint { GashaPointId = exchange.GashaPointId, Name = exchange.Name, Point = exchange.Point };
    }

    public void Decorate(UserTransaction tx, HomeEnterResponse home)
    {
        foreach (var banner in home.Gashas)
        {
            if (banner.Type == GashaType.Continuous)
            {
                banner.GashaContinuous = Continuous(tx, banner.Id);
            }
            if (banner.GashaPoint is { } point && tx.FindLocal<Common.GashaPoint>(PointTable, point.GashaPointId) is { } stored)
            {
                point.Point = stored.Point;
            }
            foreach (var state in banner.GashaButtons)
            {
                if (master.Find<Master.GashaButton>(state.Id) is { LimitType: GashaLimitType.Total or GashaLimitType.Daily } button)
                {
                    var usage = tx.Find<UserGashaButton>(banner.Id, button.Id) ?? new UserGashaButton();
                    if (usage.LastDrawnTime > 0 && Counters.Day(usage.LastDrawnTime) != Counters.Day(tx.Now))
                    {
                        usage.TodayDrawCount = 0;
                    }
                    state.RemainingDrawCount = Remaining(button, usage);
                }
            }
        }
    }

    private static Common.GashaButton Press(UserTransaction tx, string gashaId, Master.GashaButton button, int presses)
    {
        var usage = tx.Find<UserGashaButton>(gashaId, button.Id) ?? new UserGashaButton { GashaId = gashaId, GashaButtonId = button.Id };
        if (usage.LastDrawnTime > 0 && Counters.Day(usage.LastDrawnTime) != Counters.Day(tx.Now))
        {
            usage.TodayDrawCount = 0;
        }
        var remaining = Remaining(button, usage);
        if (remaining >= 0 && remaining < presses)
        {
            throw GameErrorException.Invalid($"gasha button {button.Id} has {remaining} draws left");
        }
        Pay(tx, button, presses);
        usage.LastDrawnTime = tx.Now.ToUnixTimeMilliseconds();
        usage.TodayDrawCount += presses;
        usage.TotalDrawCount += presses;
        tx.Put(usage);
        return new Common.GashaButton { Id = button.Id, RemainingDrawCount = Remaining(button, usage) };
    }

    private static int Remaining(Master.GashaButton button, UserGashaButton usage) => button.LimitType switch
    {
        GashaLimitType.Total => Math.Max(0, button.LimitCount - usage.TotalDrawCount),
        GashaLimitType.Daily => Math.Max(0, button.LimitCount - usage.TodayDrawCount),
        _ => -1,
    };

    private static void Pay(UserTransaction tx, Master.GashaButton button, int presses)
    {
        var cost = (long)button.ResourceQuantity * presses;
        switch (button.ResourceType)
        {
            case ResourceType.JewelTotal:
            {
                var balance = tx.Single<UserBalance>();
                if ((long)balance.FreeBalance + balance.PaidBalance < cost)
                {
                    throw GameErrorException.Invalid($"not enough jewels for {cost}");
                }
                var free = Math.Min(balance.FreeBalance, cost);
                balance.FreeBalance -= (int)free;
                balance.PaidBalance -= (int)(cost - free);
                tx.Put(balance);
                break;
            }
            case ResourceType.JewelPaidOnly:
            {
                var balance = tx.Single<UserBalance>();
                if (balance.PaidBalance < cost)
                {
                    throw GameErrorException.Invalid($"not enough paid jewels for {cost}");
                }
                balance.PaidBalance -= (int)cost;
                tx.Put(balance);
                break;
            }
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
            var pieces = entry.Pieces.Count > 0 ? entry.Pieces : DefaultPieces(skin.IdolCardId);
            foreach (var piece in pieces)
            {
                result.ProvidedResults.Add(Grants.Resource(tx, piece.ResourceType, piece.ResourceId, piece.Quantity));
            }
        }
        else
        {
            collection.GrantIdolCard(tx, skin.IdolCardId, skin.Id);
            result.ProvidedResults.Add(new Common.RewardResult { ResourceType = ResourceType.IdolCardSkin, ResourceId = skin.Id, Quantity = 1, AfterQuantity = 1, IsNew = true });
        }
        result.ProvidedResult = result.ProvidedResults.FirstOrDefault()?.Clone();
        return result;
    }

    private List<Common.Reward> DefaultPieces(string idolCardId)
    {
        var card = master.Get<Master.IdolCard>(idolCardId);
        var item = master.Find<Master.IdolCardPiece>(idolCardId)?.ItemId ?? "item-piece-idol_" + idolCardId["i_card-".Length..];
        var quantity = master.All<Master.IdolCardPieceQuantity>().FirstOrDefault(q => q.Rarity == card.Rarity)?.Quantity ?? 5;
        return [new Common.Reward { ResourceType = ResourceType.Item, ResourceId = item, Quantity = quantity }];
    }
}
