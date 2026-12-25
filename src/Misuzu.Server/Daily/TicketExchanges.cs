using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Google.Protobuf.WellKnownTypes;
using Misuzu.Server.Cards;
using Misuzu.Server.State;

namespace Misuzu.Server.Daily;

public sealed class TicketExchanges(ReplayStore replay, Collection collection)
{
    private const string ListPath = "/client.api.TicketExchange/ListItems";
    private const string CountTable = "TicketExchangeCount";

    private readonly Lazy<Dictionary<string, TicketExchangeListItemsResponse>> _tickets = new(() => replay.Exchanges(ListPath)
        .GroupBy(e => ((TicketExchangeListItemsRequest)e.Request).TicketItemId, StringComparer.Ordinal)
        .ToDictionary(g => g.Key, g => (TicketExchangeListItemsResponse)g.Last().Response, StringComparer.Ordinal));

    public TicketExchangeListItemsResponse List(UserTransaction tx, string ticketItemId)
    {
        var response = new TicketExchangeListItemsResponse();
        if (_tickets.Value.TryGetValue(ticketItemId, out var recorded))
        {
            response.Items.AddRange(recorded.Items.Select(i => View(tx, i)));
        }
        return response;
    }

    public TicketExchangeExecuteResponse Execute(UserTransaction tx, string itemId)
    {
        foreach (var (ticketItemId, list) in _tickets.Value)
        {
            if (list.Items.FirstOrDefault(i => i.Id == itemId) is not { } item)
            {
                continue;
            }
            if (!item.Unlocked)
            {
                throw GameErrorException.Invalid($"ticket exchange item {itemId} is locked");
            }
            Inventory.Consume(tx, ticketItemId, 1);
            var response = new TicketExchangeExecuteResponse();
            foreach (var reward in item.Rewards)
            {
                if (reward.ResourceType == ResourceType.SupportCard)
                {
                    for (var i = 0; i < Math.Max(1, reward.Quantity); i++)
                    {
                        response.RewardResults.Add(collection.GrantSupportCard(tx, reward.ResourceId));
                    }
                }
                else
                {
                    response.RewardResults.Add(Grants.Resource(tx, reward.ResourceType, reward.ResourceId, reward.Quantity));
                }
            }
            tx.PutLocal(CountTable, new Int32Value { Value = Count(tx, itemId) + 1 }, itemId);
            tx.MissionRefresh = true;
            response.Item = View(tx, item);
            return response;
        }
        throw GameErrorException.NotFound($"ticket exchange item {itemId}");
    }

    private static TicketExchangeItem View(UserTransaction tx, TicketExchangeItem recorded)
    {
        var view = recorded.Clone();
        view.ExchangedCount = recorded.ExchangedCount + Count(tx, recorded.Id);
        return view;
    }

    private static int Count(UserTransaction tx, string itemId) => tx.FindLocal<Int32Value>(CountTable, itemId)?.Value ?? 0;
}
