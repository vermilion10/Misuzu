using Campus.Common.Proto.Client.Api;
using Misuzu.Server.Road;

namespace Misuzu.Server.Handlers;

public static class TowerHandlers
{
    public static void Register(GrpcDispatcher dispatcher, IdolRoad road)
    {
        dispatcher.Map<Google.Protobuf.WellKnownTypes.Empty>("/client.api.Tower/Top", (_, tx) => road.Top(tx));
        dispatcher.Map<TowerCheckRequest>("/client.api.Tower/Check", (_, _) => new TowerCheckResponse { IsCurrentTower = true });
        dispatcher.Map<TowerListLayersRequest>("/client.api.Tower/ListLayers", (request, tx) => road.ListLayers(tx, request.TowerId));
        dispatcher.Map<TowerGetLayerRequest>("/client.api.Tower/GetLayer", (request, _) => road.GetLayer(request.TowerId, request.Number));
        dispatcher.Map<TowerUpdateMemoryDeckRequest>("/client.api.Tower/UpdateMemoryDeck", (request, tx) => road.UpdateMemoryDeck(tx, request));
        dispatcher.Map<TowerStartRequest>("/client.api.Tower/Start", (request, tx) => road.Start(tx, request));
        dispatcher.Map<TowerEndRequest>("/client.api.Tower/End", (request, tx) => road.End(tx, request));
        dispatcher.Map<TowerReceiveLayerCountRewardRequest>("/client.api.Tower/ReceiveLayerCountReward", (request, tx) => road.ReceiveLayerCountReward(tx, request));
        dispatcher.Map<TowerReceiveTotalClearRankRewardRequest>("/client.api.Tower/ReceiveTotalClearRankReward", (request, tx) => road.ReceiveTotalClearRankReward(tx, request.TargetRank));
    }
}
