using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Google.Protobuf.WellKnownTypes;
using Misuzu.Server.Cards;
using Misuzu.Server.State;
using Common = Campus.Common.Proto.Client.Common;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Daily;

public sealed class Exchanges(MasterStore master, ReplayStore replay, Collection collection)
{
    private const string CountTable = "ExchangeCount";
    private const string ResetTable = "ExchangeReset";
    private static readonly TimeSpan ResetHourJapan = TimeSpan.FromHours(5);
    private static readonly TimeSpan Japan = TimeSpan.FromHours(9);

    private Catalog? _catalog;

    private Catalog Data => _catalog ??= new Catalog(replay);

    public ExchangeListResponse List(UserTransaction tx)
    {
        var response = new ExchangeListResponse();
        foreach (var id in Data.Listed)
        {
            if (Data.Exchanges.TryGetValue(id, out var recorded) && Open(recorded, tx.Now))
            {
                response.Exchanges.Add(View(tx, recorded));
            }
        }
        return response;
    }

    public ExchangeGetResponse Get(UserTransaction tx, string exchangeId)
    {
        return new ExchangeGetResponse { Exchange = View(tx, Exchange(exchangeId, tx.Now)) };
    }

    public ExchangeExecuteResponse Execute(UserTransaction tx, ExchangeExecuteRequest request)
    {
        if (request.Count < 1)
        {
            throw GameErrorException.Invalid($"exchange count {request.Count}");
        }
        var (exchange, item) = Data.Items.TryGetValue(request.ExchangeItemId, out var found)
            ? found
            : throw GameErrorException.NotFound($"exchange item {request.ExchangeItemId}");
        if (!Open(exchange, tx.Now) || !item.Unlocked)
        {
            throw GameErrorException.Invalid($"exchange item {item.Id} is not available");
        }
        var exchanged = Count(tx, exchange, item);
        if (item.ExchangeLimit > 0 && exchanged + request.Count > item.ExchangeLimit)
        {
            throw GameErrorException.Invalid($"exchange item {item.Id} limit {item.ExchangeLimit} reached");
        }
        var price = (long)(item.ConsumptionResources.FirstOrDefault()?.ResourceQuantity ?? 0) * request.Count;
        Pay(tx, exchange.ConsumptionResourceType, exchange.ConsumptionResourceId, price);

        var response = new ExchangeExecuteResponse();
        if (item.Reward.ResourceType == ResourceType.SupportCard)
        {
            for (var i = 0; i < item.Reward.Quantity * request.Count; i++)
            {
                response.RewardResults.Add(collection.GrantSupportCard(tx, item.Reward.ResourceId));
            }
        }
        else if (Grants.CanGrant(item.Reward.ResourceType))
        {
            response.RewardResults.Add(Grants.Resource(tx, item.Reward.ResourceType, item.Reward.ResourceId, item.Reward.Quantity * request.Count));
        }
        else
        {
            throw GameErrorException.Invalid($"exchange reward {item.Reward.ResourceType} is not supported");
        }

        SetCount(tx, item.Id, exchanged + request.Count);
        var mission = exchange.ExchangeType switch
        {
            ExchangeType.Daily => MissionType.IncrementDailyExchangeCount,
            ExchangeType.Event => MissionType.IncrementEventExchangeCount,
            _ => MissionType.IncrementItemExchangeCount,
        };
        tx.Track(mission, request.Count, [exchange.Id]);
        response.ExchangeItem = ItemView(tx, exchange, item);
        return response;
    }

    public ExchangeResetResponse Reset(UserTransaction tx, string exchangeId)
    {
        var exchange = Exchange(exchangeId, tx.Now);
        if (!exchange.ManualResettable)
        {
            throw GameErrorException.Invalid($"exchange {exchangeId} cannot be reset");
        }
        var resets = Resets(tx, exchange);
        var cost = ResetPrice(exchange, resets + 1) ?? throw GameErrorException.Invalid($"exchange {exchangeId} reset limit reached");
        Pay(tx, ResourceType.JewelTotal, "", cost);
        foreach (var item in exchange.Items)
        {
            SetCount(tx, item.Id, 0);
        }
        tx.PutLocal(ResetTable, new StringValue { Value = $"{DayKey(tx.Now)}|{resets + 1}" }, exchange.Id);
        return new ExchangeResetResponse { Exchange = View(tx, exchange) };
    }

    private ExchangeInfo Exchange(string exchangeId, DateTimeOffset now)
    {
        return Data.Exchanges.TryGetValue(exchangeId, out var exchange) && Open(exchange, now)
            ? exchange
            : throw GameErrorException.NotFound($"exchange {exchangeId}");
    }

    private ExchangeInfo View(UserTransaction tx, ExchangeInfo recorded)
    {
        var view = recorded.Clone();
        view.Items.Clear();
        view.Items.AddRange(recorded.Items.Select(i => ItemView(tx, recorded, i)));
        if (recorded.ResetTimingType != ResetTimingType.Never)
        {
            view.NextResetTime = NextReset(recorded.ResetTimingType, tx.Now);
        }
        if (recorded.ManualResettable)
        {
            view.ResetCount = Resets(tx, recorded);
            view.ResetJewelQuantity = ResetPrice(recorded, view.ResetCount + 1) ?? view.ResetJewelQuantity;
        }
        return view;
    }

    private ExchangeItem ItemView(UserTransaction tx, ExchangeInfo exchange, ExchangeItem recorded)
    {
        var view = recorded.Clone();
        view.ExchangedCount = Count(tx, exchange, recorded);
        var timing = Timing(exchange, recorded);
        if (timing != ResetTimingType.Never)
        {
            view.NextResetTime = NextReset(timing, tx.Now);
        }
        return view;
    }

    private int Count(UserTransaction tx, ExchangeInfo exchange, ExchangeItem item)
    {
        var timing = Timing(exchange, item);
        if (tx.FindLocal<StringValue>(CountTable, item.Id)?.Value.Split('|') is [var period, var count])
        {
            return period == Period(timing, tx.Now) ? int.Parse(count) : 0;
        }
        return timing == ResetTimingType.Never ? Data.RecordedCounts.GetValueOrDefault(item.Id) : 0;
    }

    private void SetCount(UserTransaction tx, string itemId, int count)
    {
        var (exchange, item) = Data.Items[itemId];
        tx.PutLocal(CountTable, new StringValue { Value = $"{Period(Timing(exchange, item), tx.Now)}|{count}" }, itemId);
    }

    private int? ResetPrice(ExchangeInfo exchange, int nth)
    {
        var tiers = master.All<Master.JewelConsumptionCount>().Where(c => c.Id == exchange.JewelConsumptionCountId).ToList();
        if (tiers.Count == 0)
        {
            return exchange.ResetJewelQuantity;
        }
        return tiers.FirstOrDefault(c => c.MinCount <= nth && nth <= c.MaxCount)?.Quantity;
    }

    private static int Resets(UserTransaction tx, ExchangeInfo exchange)
    {
        return tx.FindLocal<StringValue>(ResetTable, exchange.Id)?.Value.Split('|') is [var day, var count] && day == DayKey(tx.Now)
            ? int.Parse(count)
            : 0;
    }

    private static ResetTimingType Timing(ExchangeInfo exchange, ExchangeItem item)
    {
        return exchange.ResetTimingType is not (ResetTimingType.Never or ResetTimingType.Unknown) ? exchange.ResetTimingType : item.ResetTimingType;
    }

    private static void Pay(UserTransaction tx, ResourceType type, string id, long amount)
    {
        if (amount <= 0)
        {
            return;
        }
        switch (type)
        {
            case ResourceType.Item:
                Inventory.Consume(tx, id, amount);
                break;
            case ResourceType.JewelTotal or ResourceType.Unknown:
            {
                var balance = tx.Single<UserBalance>();
                if ((long)balance.FreeBalance + balance.PaidBalance < amount)
                {
                    throw GameErrorException.Invalid($"not enough jewels ({amount})");
                }
                var free = (int)Math.Min(balance.FreeBalance, amount);
                balance.FreeBalance -= free;
                balance.PaidBalance -= (int)(amount - free);
                tx.Put(balance);
                break;
            }
            default:
                throw GameErrorException.Invalid($"exchange currency {type} is not supported");
        }
    }

    private static bool Open(ExchangeInfo exchange, DateTimeOffset now)
    {
        var ms = now.ToUnixTimeMilliseconds();
        return (exchange.StartTime == 0 || exchange.StartTime <= ms) && (exchange.EndTime == 0 || ms <= exchange.EndTime);
    }

    private static string DayKey(DateTimeOffset now) => Counters.Day(now).ToString("yyyyMMdd");

    private static string Period(ResetTimingType timing, DateTimeOffset now)
    {
        var day = Counters.Day(now);
        return timing switch
        {
            ResetTimingType.Daily => day.ToString("yyyyMMdd"),
            ResetTimingType.Weekly => day.AddDays(-(((int)day.DayOfWeek + 6) % 7)).ToString("yyyyMMdd"),
            ResetTimingType.Monthly => day.ToString("yyyyMM"),
            _ => "always",
        };
    }

    private static long NextReset(ResetTimingType timing, DateTimeOffset now)
    {
        var day = Counters.Day(now);
        var next = timing switch
        {
            ResetTimingType.Weekly => day.AddDays(7 - (((int)day.DayOfWeek + 6) % 7)),
            ResetTimingType.Monthly => new DateTime(day.Year, day.Month, 1).AddMonths(1),
            _ => day.AddDays(1),
        };
        return new DateTimeOffset(next.Add(ResetHourJapan), Japan).ToUnixTimeMilliseconds();
    }

    private sealed class Catalog
    {
        public Catalog(ReplayStore replay)
        {
            foreach (var list in replay.Every("/client.api.Exchange/List").OfType<ExchangeListResponse>())
            {
                foreach (var exchange in list.Exchanges)
                {
                    Add(exchange);
                    if (!Listed.Contains(exchange.Id))
                    {
                        Listed.Add(exchange.Id);
                    }
                }
            }
            foreach (var get in replay.Every("/client.api.Exchange/Get").OfType<ExchangeGetResponse>().Where(g => g.Exchange is not null))
            {
                Add(get.Exchange);
            }
            foreach (var reset in replay.Every("/client.api.Exchange/Reset").OfType<ExchangeResetResponse>().Where(r => r.Exchange is not null))
            {
                Add(reset.Exchange);
            }
            foreach (var executed in replay.Every("/client.api.Exchange/Execute").OfType<ExchangeExecuteResponse>().Where(e => e.ExchangeItem is not null))
            {
                RecordedCounts[executed.ExchangeItem.Id] = Math.Max(RecordedCounts.GetValueOrDefault(executed.ExchangeItem.Id), executed.ExchangeItem.ExchangedCount);
            }
            foreach (var (_, item) in Items.Values)
            {
                RecordedCounts[item.Id] = Math.Max(RecordedCounts.GetValueOrDefault(item.Id), item.ExchangedCount);
            }
        }

        public List<string> Listed { get; } = [];

        public Dictionary<string, ExchangeInfo> Exchanges { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, (ExchangeInfo Exchange, ExchangeItem Item)> Items { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, int> RecordedCounts { get; } = new(StringComparer.Ordinal);

        private void Add(ExchangeInfo exchange)
        {
            var copy = exchange.Clone();
            Exchanges[copy.Id] = copy;
            foreach (var item in copy.Items)
            {
                Items[item.Id] = (copy, item);
            }
        }
    }
}
