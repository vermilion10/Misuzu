using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Google.Protobuf.WellKnownTypes;
using Misuzu.Server.Cards;
using Misuzu.Server.Daily;
using Misuzu.Server.State;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Handlers;

public static class DailyHandlers
{
    public static void Register(GrpcDispatcher dispatcher, MasterStore master, ReplayStore replay, Gacha gacha, ScoreRush scoreRush, Collection collection, Refine.RefineSeasons refineSeasons, Contests.Contest contest, Social.Guilds guilds, bool ownEverything)
    {
        var setting = master.All<Master.Setting>().First();
        var giftLimit = Math.Max(1, setting.GiftDefaultLimitCount);
        var historyLimit = Math.Max(1, setting.GiftHistoryDefaultLimitCount);

        dispatcher.Map<Empty>("/client.api.Home/Login", (_, tx) =>
        {
            LoginBonus.Login(tx);
            Progression.SyncTrueEnds(tx, master);
            Produce.ProduceHistories.MarkMissing(tx, master, replay);
            tx.Put(ActionPoints.Settle(tx, master));
            if (ownEverything || Admin.AdminSettings.OwnEverything(tx))
            {
                collection.OwnEverything(tx);
            }
            return null;
        });

        dispatcher.Map<Empty>("/client.api.Home/Enter", (_, tx) =>
        {
            var response = replay.Find("/client.api.Home/Enter") is HomeEnterResponse recorded ? recorded.Clone() : new HomeEnterResponse();
            response.CommonResponse = null;
            response.GiftCount = Gifts.Count(tx);
            gacha.Decorate(tx, response);
            scoreRush.Decorate(tx, response);
            refineSeasons.Decorate(response, tx.Now);
            contest.Sync(tx);
            response.PvpRateSeasonTop = contest.Top(tx);
            response.PvpRateSeasonResult = null;
            response.GuildNoti = guilds.HasNews(tx);
            return response;
        });

        var work = new Work(master, Random.Shared);
        dispatcher.Map<Empty>("/client.api.Work/Top", (_, tx) => work.Top(tx));
        dispatcher.Map<Empty>("/client.api.Work/Finish", (_, tx) => work.Finish(tx));
        dispatcher.Map<WorkStartRequest>("/client.api.Work/Start", (request, tx) =>
        {
            work.Start(tx, request);
            return null;
        });
        dispatcher.Map<WorkStopRequest>("/client.api.Work/Stop", (request, tx) =>
        {
            work.Stop(tx, request.Type);
            return null;
        });
        dispatcher.Map<WorkSkipRequest>("/client.api.Work/Skip", (request, tx) => work.Skip(tx, request.Type));
        dispatcher.Map<Empty>("/client.api.Money/Receive", (_, tx) => work.ReceiveMoney(tx));

        dispatcher.Map<Empty>("/client.api.LoginBonus/Check", (_, tx) => LoginBonus.Check(tx, replay));

        dispatcher.Map<Empty>("/client.api.LoginBonus/Confirm", (_, tx) =>
        {
            LoginBonus.Confirm(tx);
            return null;
        });

        dispatcher.Map<GiftListRequest>("/client.api.Gift/List", (request, tx) => Gifts.List(tx, request.Offset, giftLimit));

        dispatcher.Map<Empty>("/client.api.Gift/Count", (_, tx) => new GiftCountResponse { Count = Gifts.Count(tx) });

        dispatcher.Map<GiftOpenRequest>("/client.api.Gift/Open", (request, tx) => Gifts.Receive(tx, request.UserGiftIds));

        dispatcher.Map<GiftListHistoryRequest>("/client.api.Gift/ListHistory", (request, tx) => Gifts.History(tx, replay, request, historyLimit));

        dispatcher.Map<ItemUseActionPointRecoveryRequest>("/client.api.Item/UseActionPointRecovery", (request, tx) =>
        {
            var item = master.Find<Master.Item>(request.ItemId);
            if (item is null || item.Type != ItemType.ActionPointRecovery || request.Quantity <= 0)
            {
                throw GameErrorException.Invalid($"item {request.ItemId} x{request.Quantity} does not recover action points");
            }
            Inventory.Consume(tx, item.Id, request.Quantity);
            ActionPoints.Add(tx, master, item.EffectValue * request.Quantity);
            return null;
        });
    }
}
