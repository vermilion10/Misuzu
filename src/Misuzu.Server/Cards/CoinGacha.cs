using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Google.Protobuf.WellKnownTypes;
using Misuzu.Server.State;
using Common = Campus.Common.Proto.Client.Common;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Cards;

public sealed class CoinGacha(MasterStore master, ReplayStore replay, Collection collection, Random random)
{
    private const string StateTable = "CoinGasha";
    private const string MonthTable = "CoinGashaMonth";
    private const int FeaturePermil = 50;

    public CoinGashaListResponse List(UserTransaction tx)
    {
        var response = new CoinGashaListResponse();
        response.CoinGashas.AddRange(Recorded().Select(g => State(tx, g.Id)!));
        return response;
    }

    public CoinGashaGetResponse Get(UserTransaction tx, string coinGashaId)
    {
        return new CoinGashaGetResponse { CoinGasha = State(tx, coinGashaId) ?? throw GameErrorException.NotFound($"coin gasha {coinGashaId}") };
    }

    public CoinGashaDrawResponse Draw(UserTransaction tx, CoinGashaDrawRequest request)
    {
        var gasha = State(tx, request.CoinGashaId) ?? throw GameErrorException.NotFound($"coin gasha {request.CoinGashaId}");
        var button = master.Find<Master.CoinGashaButton>(gasha.CoinGashaButtonId) ?? throw GameErrorException.NotFound($"coin gasha button {gasha.CoinGashaButtonId}");
        if (request.DrawCount <= 0 || request.DrawCount > button.MaxDrawCount)
        {
            throw GameErrorException.Invalid($"coin gasha {gasha.Id} x{request.DrawCount}");
        }
        if (button.ResourceType != ResourceType.Item)
        {
            throw GameErrorException.Invalid($"coin gasha {gasha.Id} costs {button.ResourceType}");
        }
        Inventory.Consume(tx, button.ResourceId, (long)button.Quantity * request.DrawCount);

        var response = new CoinGashaDrawResponse();
        for (var i = 0; i < request.DrawCount; i++)
        {
            var features = gasha.FeatureGashaRewards.Where(r => r.RemainingDrawCount > 0).ToList();
            Common.CoinGashaReward pick;
            var isFeature = features.Count > 0 && random.Next(1000) < FeaturePermil;
            if (isFeature)
            {
                var roll = random.Next(features.Sum(r => r.RemainingDrawCount));
                pick = features.First(r => (roll -= r.RemainingDrawCount) < 0);
                pick.RemainingDrawCount--;
            }
            else
            {
                pick = gasha.CommonGashaRewards[random.Next(gasha.CommonGashaRewards.Count)];
            }
            response.DrawResults.Add(new CoinGashaDrawResult
            {
                Result = new Common.RewardResult { ResourceType = pick.Reward.ResourceType, ResourceId = pick.Reward.ResourceId, Quantity = pick.Reward.Quantity },
                ProvidedResult = Provide(tx, pick.Reward),
                IsFeature = isFeature,
                IsFeaturePickup = isFeature && pick.IsPickup,
            });
        }
        gasha.TotalDrawCount += request.DrawCount;
        tx.PutLocal(StateTable, gasha, gasha.Id);
        response.CoinGasha = gasha;
        tx.Track(MissionType.IncrementShopCoinGashaDrawCount, request.DrawCount, [gasha.Id]);
        tx.MissionRefresh = true;
        return response;
    }

    private Common.RewardResult Provide(UserTransaction tx, Common.Reward reward)
    {
        return reward.ResourceType switch
        {
            ResourceType.SupportCard => collection.GrantSupportCard(tx, reward.ResourceId),
            _ when Grants.CanGrant(reward.ResourceType) => Grants.Resource(tx, reward.ResourceType, reward.ResourceId, reward.Quantity),
            _ => throw GameErrorException.Invalid($"coin gasha reward {reward.ResourceType} is not supported"),
        };
    }

    private Common.CoinGasha? State(UserTransaction tx, string coinGashaId)
    {
        var recorded = Recorded().FirstOrDefault(g => g.Id == coinGashaId);
        if (recorded is null)
        {
            return null;
        }
        var month = Month(tx.Now);
        var stored = tx.FindLocal<Common.CoinGasha>(StateTable, coinGashaId);
        var storedMonth = tx.FindLocal<Int64Value>(MonthTable, coinGashaId)?.Value ?? month;
        var state = stored ?? recorded.Clone();
        if (storedMonth != month)
        {
            state = recorded.Clone();
            state.TotalDrawCount = 0;
            foreach (var reward in state.FeatureGashaRewards)
            {
                reward.RemainingDrawCount = reward.MaxEmissionCount;
            }
            tx.PutLocal(StateTable, state, coinGashaId);
        }
        if (tx.FindLocal<Int64Value>(MonthTable, coinGashaId)?.Value != month)
        {
            tx.PutLocal(MonthTable, new Int64Value { Value = month }, coinGashaId);
        }
        return state;
    }

    private IEnumerable<Common.CoinGasha> Recorded()
    {
        return (replay.Find("/client.api.CoinGasha/List") as CoinGashaListResponse)?.CoinGashas ?? [];
    }

    private static long Month(DateTimeOffset time)
    {
        var day = Counters.Day(time);
        return day.Year * 100 + day.Month;
    }
}
