using Campus.Common.Proto.Client.Api;
using Misuzu.Server.Produce;
using Misuzu.Server.State;

namespace Misuzu.Server.Handlers;

public static class ProduceHandlers
{
    public static void Register(GrpcDispatcher dispatcher, MasterStore master, ReplayStore replay, ILogger logger)
    {
        dispatcher.Map<ProduceStartRequest>("/client.api.Produce/Start", (request, tx) =>
            ProduceStarter.Start(tx, master, replay, request, Random.Shared, logger));
    }
}
