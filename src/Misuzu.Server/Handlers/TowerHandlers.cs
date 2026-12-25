using Campus.Common.Proto.Client.Api;
using Misuzu.Server.Road;

namespace Misuzu.Server.Handlers;

public static class TowerHandlers
{
    public static void Register(GrpcDispatcher dispatcher, IdolRoad road, Social.Friends friends)
    {
        dispatcher.Map<Google.Protobuf.WellKnownTypes.Empty>("/client.api.Tower/Top", (_, tx) => road.Top(tx));
        dispatcher.Map<TowerCheckRequest>("/client.api.Tower/Check", (_, _) => new TowerCheckResponse { IsCurrentTower = true });
        dispatcher.Map<TowerListLayersRequest>("/client.api.Tower/ListLayers", (request, tx) => road.ListLayers(tx, request.TowerId));
        dispatcher.Map<TowerGetLayerRequest>("/client.api.Tower/GetLayer", (request, tx) => road.GetLayer(tx, request.TowerId, request.Number));
        dispatcher.Map<TowerUpdateMemoryDeckRequest>("/client.api.Tower/UpdateMemoryDeck", (request, tx) => road.UpdateMemoryDeck(tx, request));
        dispatcher.Map<TowerStartRequest>("/client.api.Tower/Start", (request, tx) => road.Start(tx, request));
        dispatcher.Map<TowerEndRequest>("/client.api.Tower/End", (request, tx) => road.End(tx, request));
        dispatcher.Map<TowerReceiveLayerCountRewardRequest>("/client.api.Tower/ReceiveLayerCountReward", (request, tx) => road.ReceiveLayerCountReward(tx, request));
        dispatcher.Map<TowerReceiveTotalClearRankRewardRequest>("/client.api.Tower/ReceiveTotalClearRankReward", (request, tx) => road.ReceiveTotalClearRankReward(tx, request.TargetRank));
        dispatcher.Map<TowerGetRankingRequest>("/client.api.Tower/GetRanking", (request, tx) => friends.MarkBlocked(tx, road.Ranking(tx, request.TowerId)));
        dispatcher.Map<TowerGetPastSeasonRankingRequest>("/client.api.Tower/GetPastSeasonRanking", (request, tx) => friends.MarkBlocked(tx, road.PastRanking(tx, request)));
        dispatcher.Map<TowerGetLayerIdolCardRankingTopRequest>("/client.api.Tower/GetLayerIdolCardRankingTop", (request, tx) => friends.MarkBlocked(tx, road.FloorRankings(tx, request)));
        dispatcher.Map<TowerGetPastSeasonLayerIdolCardRankingTopRequest>("/client.api.Tower/GetPastSeasonLayerIdolCardRankingTop", (request, tx) => friends.MarkBlocked(tx, road.PastFloorRankings(tx, request)));
        dispatcher.Map<TowerGetLayerIdolCardRankingRequest>("/client.api.Tower/GetLayerIdolCardRanking", (request, tx) => friends.MarkBlocked(tx, road.CardRanking(tx, request)));
        dispatcher.Map<TowerGetPastSeasonLayerIdolCardRankingRequest>("/client.api.Tower/GetPastSeasonLayerIdolCardRanking", (request, tx) => friends.MarkBlocked(tx, road.PastCardRanking(tx, request)));
        dispatcher.Map<TowerGetRankingDeckRequest>("/client.api.Tower/GetRankingDeck", (request, tx) => road.RankingDeck(tx, request));
        dispatcher.Map<TowerListLayerPlayerHistoriesRequest>("/client.api.Tower/ListLayerPlayerHistories", (request, tx) => road.Histories(tx, request.TowerId, request.Number));
    }
}
