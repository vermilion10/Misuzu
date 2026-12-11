using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Misuzu.Server.State;
using Common = Campus.Common.Proto.Client.Common;

namespace Misuzu.Server.Daily;

public static class Gifts
{
    private const string Table = "Gift";
    private const string HistoryTable = "GiftHistory";
    private const string HistorySeedTable = "GiftHistorySeed";
    private static readonly TimeSpan ItemLimit = TimeSpan.FromDays(30);

    public static GiftListResponse.Types.UserGift Send(UserTransaction tx, ResourceType type, string resourceId, int quantity, string message)
    {
        var gift = new GiftListResponse.Types.UserGift
        {
            UserGiftId = Guid.NewGuid().ToString(),
            ResourceType = type,
            ResourceId = resourceId,
            Quantity = quantity,
            Message = message,
            LimitTime = type == ResourceType.Item ? (tx.Now + ItemLimit).ToUnixTimeMilliseconds() : 0,
            CreatedAt = tx.Now.ToUnixTimeMilliseconds(),
        };
        tx.PutLocal(Table, gift, gift.UserGiftId);
        return gift;
    }

    public static List<GiftListResponse.Types.UserGift> Open(UserTransaction tx)
    {
        var now = tx.Now.ToUnixTimeMilliseconds();
        return tx.AllLocal<GiftListResponse.Types.UserGift>(Table)
            .Where(g => g.LimitTime == 0 || g.LimitTime > now)
            .OrderByDescending(g => g.CreatedAt)
            .ThenBy(g => g.UserGiftId, StringComparer.Ordinal)
            .ToList();
    }

    public static int Count(UserTransaction tx) => Open(tx).Count;

    public static GiftListResponse List(UserTransaction tx, int offset, int limit)
    {
        var gifts = Open(tx);
        offset = Math.Clamp(offset, 0, gifts.Count);
        var response = new GiftListResponse { Count = gifts.Count, Offset = offset, HasNext = offset + limit < gifts.Count };
        response.UserGifts.AddRange(gifts.Skip(offset).Take(limit));
        return response;
    }

    public static GiftOpenResponse Receive(UserTransaction tx, IEnumerable<string> userGiftIds)
    {
        var response = new GiftOpenResponse();
        var now = tx.Now.ToUnixTimeMilliseconds();
        foreach (var id in userGiftIds.Distinct(StringComparer.Ordinal))
        {
            var gift = tx.FindLocal<GiftListResponse.Types.UserGift>(Table, id);
            if (gift is null || (gift.LimitTime != 0 && gift.LimitTime <= now) || !Grants.CanGrant(gift.ResourceType))
            {
                response.UnopenedUserGiftIds.Add(id);
                continue;
            }
            response.RewardResults.Add(Grants.Resource(tx, gift.ResourceType, gift.ResourceId, gift.Quantity));
            tx.DeleteLocal(Table, id);
            tx.PutLocal(HistoryTable, new GiftListHistoryResponse.Types.UserGiftHistory
            {
                UserGiftId = gift.UserGiftId,
                ResourceType = gift.ResourceType,
                ResourceId = gift.ResourceId,
                Quantity = gift.Quantity,
                Message = gift.Message,
                SentTime = gift.CreatedAt,
                ReceivedTime = now,
            }, gift.UserGiftId);
            response.OpenedUserGiftIds.Add(id);
        }
        return response;
    }

    public static void Delete(UserTransaction tx, string userGiftId)
    {
        _ = tx.FindLocal<GiftListResponse.Types.UserGift>(Table, userGiftId) ?? throw new KeyNotFoundException($"gift {userGiftId}");
        tx.DeleteLocal(Table, userGiftId);
    }

    public static List<GiftListHistoryResponse.Types.UserGiftHistory> Received(UserTransaction tx, int limit)
    {
        return tx.AllLocal<GiftListHistoryResponse.Types.UserGiftHistory>(HistoryTable)
            .OrderByDescending(h => h.ReceivedTime)
            .Take(limit)
            .ToList();
    }

    public static GiftListHistoryResponse History(UserTransaction tx, ReplayStore replay, GiftListHistoryRequest request, int limit)
    {
        SeedHistory(tx, replay);
        var filters = request.Filters.ToHashSet();
        var rows = tx.AllLocal<GiftListHistoryResponse.Types.UserGiftHistory>(HistoryTable)
            .Where(h => filters.Count == 0 || filters.Contains(Filter(h.ResourceType)));
        rows = request.IsDesc
            ? rows.OrderByDescending(h => h.ReceivedTime).ThenByDescending(h => h.SentTime)
            : rows.OrderBy(h => h.ReceivedTime).ThenBy(h => h.SentTime);
        var response = new GiftListHistoryResponse();
        response.UserGiftHistories.AddRange(rows.Take(limit));
        return response;
    }

    private static void SeedHistory(UserTransaction tx, ReplayStore replay)
    {
        if (tx.FindLocal<Common.Reward>(HistorySeedTable, "done") is not null)
        {
            return;
        }
        foreach (var recorded in replay.Every("/client.api.Gift/ListHistory").OfType<GiftListHistoryResponse>())
        {
            foreach (var history in recorded.UserGiftHistories)
            {
                if (tx.FindLocal<GiftListHistoryResponse.Types.UserGiftHistory>(HistoryTable, history.UserGiftId) is null)
                {
                    tx.PutLocal(HistoryTable, history.Clone(), history.UserGiftId);
                }
            }
        }
        tx.PutLocal(HistorySeedTable, new Common.Reward(), "done");
    }

    private static GiftFilterType Filter(ResourceType type) => type switch
    {
        ResourceType.SupportCard => GiftFilterType.SupportCard,
        ResourceType.JewelTotal or ResourceType.JewelPaidOnly => GiftFilterType.Jewel,
        ResourceType.Memory => GiftFilterType.Memory,
        ResourceType.Item => GiftFilterType.Item,
        ResourceType.Costume or ResourceType.CostumeHead => GiftFilterType.Costume,
        _ => GiftFilterType.Other,
    };
}
