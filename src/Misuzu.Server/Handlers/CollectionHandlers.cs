using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.State;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Handlers;

public static class CollectionHandlers
{
    private const string StoryKeyItemId = "item-commu-key-001";

    public static void Register(GrpcDispatcher dispatcher, MasterStore master)
    {
        dispatcher.Map<MemoryExchangeRequest>("/client.api.Memory/Exchange", (request, tx) =>
        {
            foreach (var id in request.UserMemoryIds.Distinct())
            {
                var memory = tx.Find<UserMemory>(id) ?? throw GameErrorException.NotFound($"memory {id}");
                if (memory.IsProtected)
                {
                    throw GameErrorException.Invalid($"memory {id} is protected");
                }
                var item = master.All<Master.MemoryExchangeItem>().FirstOrDefault(e => e.PlanType == memory.PlanType)
                    ?? throw GameErrorException.Invalid($"no exchange item for {memory.PlanType}");
                var quantity = master.All<Master.MemoryExchangeItemQuantity>().FirstOrDefault(q => q.Grade == memory.Grade)?.Quantity ?? 0;
                tx.Delete(memory);
                if (quantity > 0)
                {
                    Grants.Item(tx, item.ItemId, quantity);
                }
            }
            Contests.Contest.ForgetMemories(tx);
            return new MemoryExchangeResponse();
        });

        dispatcher.Map<StoryUnlockProduceStoryRequest>("/client.api.Story/UnlockProduceStory", (request, tx) =>
        {
            if (master.Find<Master.ProduceStory>(request.ProduceStoryId) is null)
            {
                throw GameErrorException.NotFound($"produce story {request.ProduceStoryId}");
            }
            if (tx.Find<UserProduceStory>(request.ProduceStoryId) is null)
            {
                Inventory.Consume(tx, StoryKeyItemId, 1);
                tx.Put(new UserProduceStory { StoryId = request.ProduceStoryId });
            }
            return new StoryUnlockProduceStoryResponse();
        });

        dispatcher.Map<CostumeSetRandomRequest>("/client.api.Costume/SetRandom", (request, tx) =>
        {
            foreach (var random in request.RandomCharacterCostumes)
            {
                var costume = tx.Find<UserCharacterCostume>(random.CharacterId, request.SetType)
                    ?? new UserCharacterCostume { CharacterId = random.CharacterId, SetType = request.SetType };
                costume.CostumeId = "";
                costume.CostumeHeadId = "";
                costume.UseDefaultCostumeHead = random.UseDefaultCostumeHead;
                costume.ExcludeCostumeIds.Clear();
                costume.ExcludeCostumeIds.AddRange(random.ExcludeCostumeIds);
                costume.ExcludeCostumeHeadIds.Clear();
                costume.ExcludeCostumeHeadIds.AddRange(random.ExcludeCostumeHeadIds);
                tx.Put(costume);
            }
            return new CostumeSetRandomResponse();
        });

        dispatcher.Map<CostumeCheckRequest>("/client.api.Costume/Check", (request, tx) =>
        {
            if (request.CostumeId.Length > 0 && tx.Find<UserCostume>(request.CostumeId) is { Checked: false } costume)
            {
                costume.Checked = true;
                tx.Put(costume);
            }
            if (request.CostumeHeadId.Length > 0 && tx.Find<UserCostumeHead>(request.CostumeHeadId) is { Checked: false } head)
            {
                head.Checked = true;
                tx.Put(head);
            }
            return new CostumeCheckResponse();
        });

        dispatcher.Map<ProduceViewPictureBookLiveRequest>("/client.api.Produce/ViewPictureBookLive", (request, tx) =>
        {
            foreach (var live in tx.All<UserProduceLive>().Where(l => l.MusicId == request.MusicId && !l.Viewed).ToList())
            {
                live.Viewed = true;
                tx.Put(live);
            }
            return new ProduceViewPictureBookLiveResponse();
        });
    }
}
