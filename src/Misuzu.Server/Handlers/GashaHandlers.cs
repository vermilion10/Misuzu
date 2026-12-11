using Campus.Common.Proto.Client.Api;
using Misuzu.Server.Cards;

namespace Misuzu.Server.Handlers;

public static class GashaHandlers
{
    public static void Register(GrpcDispatcher dispatcher, Gacha gacha)
    {
        dispatcher.Map<GashaDrawRequest>("/client.api.Gasha/Draw", (request, tx) => gacha.Draw(tx, request));
    }
}
