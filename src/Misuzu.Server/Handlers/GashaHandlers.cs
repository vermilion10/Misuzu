using Campus.Common.Proto.Client.Api;
using Misuzu.Server.Cards;

namespace Misuzu.Server.Handlers;

public static class GashaHandlers
{
    public static void Register(GrpcDispatcher dispatcher, Gacha gacha, CoinGacha coinGacha)
    {
        dispatcher.Map<GashaDrawRequest>("/client.api.Gasha/Draw", (request, tx) => gacha.Draw(tx, request));
        dispatcher.Map<Google.Protobuf.WellKnownTypes.Empty>("/client.api.CoinGasha/List", (_, tx) => coinGacha.List(tx));
        dispatcher.Map<CoinGashaGetRequest>("/client.api.CoinGasha/Get", (request, tx) => coinGacha.Get(tx, request.CoinGashaId));
        dispatcher.Map<CoinGashaDrawRequest>("/client.api.CoinGasha/Draw", (request, tx) => coinGacha.Draw(tx, request));
    }
}
