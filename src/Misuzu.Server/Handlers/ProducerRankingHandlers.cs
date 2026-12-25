using Campus.Common.Proto.Client.Api;
using Google.Protobuf.WellKnownTypes;
using Misuzu.Server.Social;

namespace Misuzu.Server.Handlers;

public static class ProducerRankingHandlers
{
    public static void Register(GrpcDispatcher dispatcher, ProducerRankings rankings)
    {
        dispatcher.Map<Empty>("/client.api.ProducerRanking/Top", (_, tx) => rankings.Top(tx));
        dispatcher.Map<ProducerRankingCharacterRequest>("/client.api.ProducerRanking/Character", (request, tx) => rankings.Character(tx, request.CharacterId, request.PublicUserId));
        dispatcher.Map<ProducerRankingRankingRequest>("/client.api.ProducerRanking/Ranking", (request, tx) => rankings.Ranking(tx, request.CharacterId));
        dispatcher.Map<ProducerRankingListRankRewardRequest>("/client.api.ProducerRanking/ListRankReward", (request, _) => new ProducerRankingListRankRewardResponse { CharacterId = request.CharacterId });
        dispatcher.Map<ProducerRankingTopHistoryRequest>("/client.api.ProducerRanking/TopHistory", (request, tx) => rankings.TopHistory(tx, request.ProducerRankingId));
        dispatcher.Map<ProducerRankingRankingHistoryRequest>("/client.api.ProducerRanking/RankingHistory", (request, tx) => rankings.RankingHistory(tx, request.ProducerRankingId, request.CharacterId));
        dispatcher.Map<ProducerRankingCharacterHistoryRequest>("/client.api.ProducerRanking/CharacterHistory", (request, tx) => rankings.CharacterHistory(tx, request.ProducerRankingId, request.CharacterId, request.PublicUserId));
        dispatcher.Map<ProducerRankingGetTowerLayerRequest>("/client.api.ProducerRanking/GetTowerLayer", (request, tx) => rankings.TowerLayer(tx, request.TowerId, request.Number));
    }
}
