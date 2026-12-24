using Campus.Common.Proto.Client.Api;
using Google.Protobuf.WellKnownTypes;
using Misuzu.Server.Cards;
using Misuzu.Server.Daily;

namespace Misuzu.Server.Handlers;

public static class ScoreRushHandlers
{
    public static void Register(GrpcDispatcher dispatcher, ScoreRush rush, CoinGacha coinGacha)
    {
        dispatcher.Map<Empty>("/client.api.Produce/Top", (_, tx) => rush.Top(tx));
        dispatcher.Map<Empty>("/client.api.Home/ListEvent", (_, tx) => rush.Events(tx));
        dispatcher.Map<Empty>("/client.api.ProduceHighScore/Get", (_, tx) => rush.Get(tx, coinGacha));
        dispatcher.Map<ProduceHighScoreRankingRequest>("/client.api.ProduceHighScore/Ranking", (request, tx) => rush.Ranking(tx, request.CharacterId));
        dispatcher.Map<Empty>("/client.api.ProduceHighScore/ListRankReward", (_, tx) => rush.RankRewards(tx));
    }
}
