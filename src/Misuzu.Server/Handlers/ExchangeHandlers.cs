using Campus.Common.Proto.Client.Api;
using Misuzu.Server.Daily;

namespace Misuzu.Server.Handlers;

public static class ExchangeHandlers
{
    public static void Register(GrpcDispatcher dispatcher, Exchanges exchanges)
    {
        dispatcher.Map<ExchangeListRequest>("/client.api.Exchange/List", (_, tx) => exchanges.List(tx));
        dispatcher.Map<ExchangeGetRequest>("/client.api.Exchange/Get", (request, tx) => exchanges.Get(tx, request.ExchangeId));
        dispatcher.Map<ExchangeExecuteRequest>("/client.api.Exchange/Execute", (request, tx) => exchanges.Execute(tx, request));
        dispatcher.Map<ExchangeResetRequest>("/client.api.Exchange/Reset", (request, tx) => exchanges.Reset(tx, request.ExchangeId));
    }
}
