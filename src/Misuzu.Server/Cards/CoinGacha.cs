using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Google.Protobuf.WellKnownTypes;
using Misuzu.Server.State;
using Common = Campus.Common.Proto.Client.Common;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Cards;

public sealed class CoinGacha(MasterStore master, ReplayStore replay, Collection collection, Daily.ScoreRush scoreRush, Random random)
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
        var isBox = gasha.Type == CoinGashaType.Box;
        if (isBox && request.DrawCount > gasha.FeatureGashaRewards.Concat(gasha.CommonGashaRewards).Sum(r => r.RemainingDrawCount))
        {
            throw GameErrorException.Invalid($"coin gasha {gasha.Id} has fewer than {request.DrawCount} rewards left");
        }
        Inventory.Consume(tx, button.ResourceId, (long)button.Quantity * request.DrawCount);

        var response = new CoinGashaDrawResponse();
        for (var i = 0; i < request.DrawCount; i++)
        {
            var features = gasha.FeatureGashaRewards.Where(r => r.RemainingDrawCount > 0).ToList();
            Common.CoinGashaReward pick;
            bool isFeature;
            if (isBox)
            {
                var rewards = gasha.FeatureGashaRewards.Concat(gasha.CommonGashaRewards).ToList();
                var roll = random.Next(rewards.Sum(r => r.RemainingDrawCount));
                pick = rewards.First(r => (roll -= r.RemainingDrawCount) < 0);
                pick.RemainingDrawCount--;
                isFeature = features.Contains(pick);
            }
            else if (isFeature = features.Count > 0 && random.Next(1000) < FeaturePermil)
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
        gasha.IsResettable = isBox && CanReset(gasha);
        tx.PutLocal(StateTable, gasha, gasha.Id);
        response.CoinGasha = gasha;
        tx.Track(MissionType.IncrementShopCoinGashaDrawCount, request.DrawCount, [gasha.Id]);
        tx.MissionRefresh = true;
        return response;
    }

    public CoinGashaResetBoxResponse ResetBox(UserTransaction tx, string coinGashaId)
    {
        var gasha = State(tx, coinGashaId);
        if (gasha is not { Type: CoinGashaType.Box } || !CanReset(gasha))
        {
            throw GameErrorException.Invalid($"coin gasha {coinGashaId} cannot be reset");
        }
        var previous = new Common.CoinGashaBox();
        previous.FeatureGashaRewards.AddRange(gasha.FeatureGashaRewards);
        previous.CommonGashaRewards.AddRange(gasha.CommonGashaRewards);
        gasha.PrevBoxList.Add(previous);
        var next = gasha.NextBoxList.FirstOrDefault()?.Clone() ?? previous.Clone();
        if (gasha.NextBoxList.Count > 1)
        {
            gasha.NextBoxList.RemoveAt(0);
        }
        gasha.FeatureGashaRewards.Clear();
        gasha.FeatureGashaRewards.AddRange(next.FeatureGashaRewards);
        gasha.CommonGashaRewards.Clear();
        gasha.CommonGashaRewards.AddRange(next.CommonGashaRewards);
        Refill(gasha);
        gasha.ResetCount++;
        gasha.IsResettable = false;
        tx.PutLocal(StateTable, gasha, gasha.Id);
        return new CoinGashaResetBoxResponse { CoinGasha = gasha };
    }

    private static bool CanReset(Common.CoinGasha gasha)
    {
        var rewards = gasha.FeatureGashaRewards.Count > 0 ? gasha.FeatureGashaRewards : gasha.CommonGashaRewards;
        return rewards.All(r => r.RemainingDrawCount == 0);
    }

    private static Common.CoinGasha BoxState(UserTransaction tx, Common.CoinGasha box)
    {
        if (tx.FindLocal<Common.CoinGasha>(StateTable, box.Id) is { } stored)
        {
            stored.EndTime = box.EndTime;
            return stored;
        }
        Refill(box);
        return box;
    }

    private static void Refill(Common.CoinGasha gasha)
    {
        foreach (var reward in gasha.FeatureGashaRewards.Concat(gasha.CommonGashaRewards))
        {
            reward.RemainingDrawCount = reward.MaxEmissionCount;
        }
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
        if (scoreRush.Box(tx) is { } box && box.Id == coinGashaId)
        {
            return BoxState(tx, box);
        }
        var recorded = Recorded().FirstOrDefault(g => g.Id == coinGashaId);
        if (recorded is null)
        {
            return null;
        }
        if (recorded.Type == CoinGashaType.Box)
        {
            return BoxState(tx, FirstBox(coinGashaId));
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

    private Common.CoinGasha FirstBox(string coinGashaId)
    {
        var box = replay.Every("/client.api.CoinGasha/List").OfType<CoinGashaListResponse>()
            .SelectMany(r => r.CoinGashas)
            .First(g => g.Id == coinGashaId)
            .Clone();
        box.TotalDrawCount = 0;
        box.ResetCount = 0;
        box.IsResettable = false;
        box.PrevBoxList.Clear();
        return box;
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
