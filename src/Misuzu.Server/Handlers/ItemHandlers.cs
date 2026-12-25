using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.Cards;
using Misuzu.Server.Daily;
using Misuzu.Server.State;
using Common = Campus.Common.Proto.Client.Common;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Handlers;

public static class ItemHandlers
{
    private const string MoneyItemId = "item-money";
    private const string StoryKeyItemId = "item-commu-key-001";

    public static void Register(GrpcDispatcher dispatcher, MasterStore master, ReplayStore replay, Collection collection, Missions missions)
    {
        dispatcher.Map<ItemSellRequest>("/client.api.Item/Sell", (request, tx) =>
        {
            var item = master.Find<Master.Item>(request.ItemId) ?? throw GameErrorException.NotFound($"item {request.ItemId}");
            if (request.Quantity <= 0 || item.SellPrice <= 0)
            {
                throw GameErrorException.Invalid($"sell {request.Quantity} of {request.ItemId}");
            }
            Inventory.Consume(tx, item.Id, request.Quantity);
            var limit = master.All<Master.LimitItem>().FirstOrDefault(l => l.Type == ItemType.Money)?.Limit ?? int.MaxValue;
            var owned = tx.All<UserItem>().Where(i => i.ItemId == MoneyItemId).Sum(i => i.Quantity);
            var earned = Math.Min((long)item.SellPrice * request.Quantity, Math.Max(0, limit - owned));
            Grants.Item(tx, MoneyItemId, (int)earned);
            return null;
        });

        dispatcher.Map<ItemExchangeIdolCardPieceRequest>("/client.api.Item/ExchangeIdolCardPiece", (request, tx) =>
        {
            if (request.ExchangeInfoMap.Count == 0)
            {
                throw GameErrorException.Invalid("no idol card pieces to exchange");
            }
            var rewards = new Dictionary<(ResourceType Type, string Id), long>();
            foreach (var (idolCardId, quantity) in request.ExchangeInfoMap)
            {
                var piece = master.Find<Master.IdolCardPiece>(idolCardId) ?? throw GameErrorException.NotFound($"idol card piece {idolCardId}");
                if (quantity <= 0 || piece.ExchangeReward is null)
                {
                    throw GameErrorException.Invalid($"exchange {quantity} pieces of {idolCardId}");
                }
                Inventory.Consume(tx, piece.ItemId, quantity);
                var key = (piece.ExchangeReward.ResourceType, piece.ExchangeReward.ResourceId);
                rewards[key] = rewards.GetValueOrDefault(key) + (long)piece.ExchangeReward.Quantity * quantity;
            }
            var response = new ItemExchangeIdolCardPieceResponse();
            response.RewardResults.AddRange(rewards.Select(r => Grants.Resource(tx, r.Key.Type, r.Key.Id, checked((int)r.Value))));
            return response;
        });

        var tickets = new TicketExchanges(replay, collection);
        dispatcher.Map<TicketExchangeListItemsRequest>("/client.api.TicketExchange/ListItems", (request, tx) => tickets.List(tx, request.TicketItemId));
        dispatcher.Map<TicketExchangeExecuteRequest>("/client.api.TicketExchange/Execute", (request, tx) => tickets.Execute(tx, request.TicketExchangeItemId));

        dispatcher.Map<StoryUnlockRequest>("/client.api.Story/Unlock", (request, tx) =>
        {
            var story = master.Find<Master.Story>(request.StoryId) ?? throw GameErrorException.NotFound($"story {request.StoryId}");
            var row = tx.Find<UserStory>(story.Id) ?? new UserStory { StoryId = story.Id };
            if (row.IsUnlocked || row.Read)
            {
                return null;
            }
            if (!master.All<Master.ConditionSet>().Any(c => c.Id == story.UnlockConditionSetId && c.ConditionType == ConditionType.StoryUnlockKeyUse))
            {
                throw GameErrorException.Invalid($"story {story.Id} does not open with a key");
            }
            if (story.PreviousStoryId.Length > 0 && tx.Find<UserStory>(story.PreviousStoryId) is not { Read: true })
            {
                throw GameErrorException.Invalid($"story {story.PreviousStoryId} is not read yet");
            }
            Inventory.Consume(tx, StoryKeyItemId, 1);
            row.IsUnlocked = true;
            tx.Put(row);
            return null;
        });

        dispatcher.Map<StoryUnlockDearnessStoryRequest>("/client.api.Story/UnlockDearnessStory", (request, tx) =>
        {
            var level = master.All<Master.CharacterDearnessLevel>().FirstOrDefault(d => d.CharacterId == request.CharacterId && d.DearnessLevel == request.DearnessLevel)
                ?? throw GameErrorException.NotFound($"bond story {request.CharacterId} {request.DearnessLevel}");
            var row = tx.Find<UserDearnessStory>(request.CharacterId, request.DearnessLevel)
                ?? new UserDearnessStory { CharacterId = request.CharacterId, DearnessLevel = request.DearnessLevel };
            if (row.ItemUnlocked || Progression.IsReached(row))
            {
                return null;
            }
            var itemId = master.Get<Master.Character>(request.CharacterId).DearnessStoryUnlockItemId;
            if (itemId.Length == 0 || level.ItemUnlockConditionSetId.Length == 0 || !Conditions.Met(tx, master, level.ItemUnlockConditionSetId, request.CharacterId))
            {
                throw GameErrorException.Invalid($"bond story {request.CharacterId} {request.DearnessLevel} does not open with an item");
            }
            Inventory.Consume(tx, itemId, 1);
            row.ItemUnlocked = true;
            tx.Put(row);
            return null;
        });

        dispatcher.Map<CharacterCheckRosterRequest>("/client.api.Character/CheckRoster", (request, tx) =>
        {
            _ = master.Find<Master.Character>(request.CharacterId) ?? throw GameErrorException.NotFound($"character {request.CharacterId}");
            var row = tx.Find<UserCharacterRoster>(request.CharacterId) ?? new UserCharacterRoster { CharacterId = request.CharacterId };
            if (!row.ViewedPlayable)
            {
                row.ViewedPlayable = true;
                tx.Put(row);
            }
            return null;
        });

        dispatcher.Map<MissionUrlTransitionRequest>("/client.api.Mission/UrlTransition", (request, tx) =>
        {
            tx.Track(MissionType.IncrementUrlTransition, 1, [request.Url]);
            return null;
        });

        dispatcher.Map<MissionExchangePassPointRequest>("/client.api.Mission/ExchangePassPoint", (request, tx) =>
        {
            missions.ExchangePassPoint(tx, request.MissionPassId, request.Threshold);
            return null;
        });
    }
}
