using Campus.Common.Proto.Client.Api;
using Misuzu.Server.Daily;

namespace Misuzu.Server.Handlers;

public static class MissionHandlers
{
    public static void Register(GrpcDispatcher dispatcher, Missions missions)
    {
        dispatcher.BeforeCommit = missions.Apply;
        dispatcher.Map<MissionReceiveRequest>("/client.api.Mission/Receive", (request, tx) => missions.Receive(tx, request));
        dispatcher.Map<MissionReceiveGroupRequest>("/client.api.Mission/ReceiveGroup", (request, tx) => missions.ReceiveGroup(tx, request.MissionGroupId));
        dispatcher.Map<MissionReceiveGroupAllRequest>("/client.api.Mission/ReceiveGroupAll", (request, tx) => missions.ReceiveGroupAll(tx, request.MissionGroupId));
        dispatcher.Map<MissionReceivePassRequest>("/client.api.Mission/ReceivePass", (request, tx) =>
        {
            missions.ReceivePass(tx, request);
            return null;
        });
    }
}
