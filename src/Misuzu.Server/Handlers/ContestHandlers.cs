using Campus.Common.Proto.Client.Api;
using Google.Protobuf.WellKnownTypes;
using Misuzu.Server.Contests;

namespace Misuzu.Server.Handlers;

public static class ContestHandlers
{
    public static void Register(GrpcDispatcher dispatcher, Contest contest, Social.Friends friends)
    {
        dispatcher.Map<Empty>("/client.api.PvpRate/Initialize", (_, tx) => contest.Initialize(tx));
        dispatcher.Map<Empty>("/client.api.PvpRate/Get", (_, tx) => friends.MarkBlocked(tx, contest.Get(tx)));
        dispatcher.Map<PvpRateStartRequest>("/client.api.PvpRate/Start", (request, tx) => contest.Start(tx, request.RivalType));
        dispatcher.Map<PvpRateEndRequest>("/client.api.PvpRate/End", (request, tx) => contest.End(tx, request.Stages));
        dispatcher.Map<Empty>("/client.api.PvpRate/PlayTest", (_, tx) => contest.PlayTest(tx));
        dispatcher.Map<Empty>("/client.api.PvpRate/ListRanking", (_, tx) => friends.MarkBlocked(tx, contest.Ranking(tx)));
        dispatcher.Map<Empty>("/client.api.PvpRate/ListHistory", (_, tx) => friends.MarkBlocked(tx, contest.Histories(tx)));
        dispatcher.Map<PvpRateGetHistoryRequest>("/client.api.PvpRate/GetHistory", (request, tx) => contest.Replay(tx, request.PlayTime));
        dispatcher.Map<PvpRateUpdateUserPvpRateUnitRequest>("/client.api.PvpRate/UpdateUserPvpRateUnit", (request, tx) =>
        {
            contest.UpdateUnit(tx, request.StageFormations);
            return null;
        });
        dispatcher.Map<PvpRateUpdateUserPvpRateDeckRequest>("/client.api.PvpRate/UpdateUserPvpRateDeck", (request, tx) =>
        {
            contest.UpdateDeck(tx, request);
            return null;
        });
    }
}
