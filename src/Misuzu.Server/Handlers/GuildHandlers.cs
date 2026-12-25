using Campus.Common.Proto.Client.Api;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Misuzu.Server.Social;
using Misuzu.Server.State;

namespace Misuzu.Server.Handlers;

public static class GuildHandlers
{
    public static void Register(GrpcDispatcher dispatcher, Guilds guilds)
    {
        dispatcher.Map<Empty>("/client.api.Guild/Top", (_, tx) => guilds.Top(tx));
        dispatcher.Map<GuildSearchRequest>("/client.api.Guild/Search", (request, tx) => guilds.Search(tx, request));
        dispatcher.Map<GuildGetRequest>("/client.api.Guild/Get", (request, tx) => guilds.Get(tx, request.PublicGuildId));
        Do<GuildEstablishRequest>("Establish", (request, tx) => guilds.Establish(tx, request));
        Do<GuildEditDetailRequest>("EditDetail", (request, tx) => guilds.EditDetail(tx, request));
        Do<GuildEditLeaderMessageRequest>("EditLeaderMessage", (request, tx) => guilds.EditMessage(tx, request.LeaderMessage));
        Do<GuildApplyJoinRequestRequest>("ApplyJoinRequest", (request, tx) => guilds.Apply(tx, request.PublicGuildId));
        Do<GuildCancelJoinRequestRequest>("CancelJoinRequest", (request, tx) => guilds.CancelRequest(tx, request.PublicGuildId));
        dispatcher.Map<Empty>("/client.api.Guild/ListJoinRequest", (_, tx) => guilds.ListRequests(tx));
        Do<GuildApproveJoinRequestRequest>("ApproveJoinRequest", (request, tx) => guilds.Approve(tx, request.PublicUserId));
        Do<GuildRejectJoinRequestRequest>("RejectJoinRequest", (request, tx) => guilds.Reject(tx, request.PublicUserIds));
        Do<Empty>("Leave", (_, tx) => guilds.Leave(tx));
        Do<GuildDismissRequest>("Dismiss", (request, tx) => guilds.Dismiss(tx, request.PublicUserId));
        Do<GuildChangeLeaderRequest>("ChangeLeader", (request, tx) => guilds.ChangeLeader(tx, request.PublicUserId));
        dispatcher.Map<Empty>("/client.api.Guild/ListMember", (_, tx) => guilds.ListMembers(tx));
        Do<Empty>("Dissolve", (_, tx) => guilds.Dissolve(tx));
        dispatcher.Map<Empty>("/client.api.Guild/ListDonationRequest", (_, tx) => guilds.ListDonations(tx));
        Do<GuildRequestDonationRequest>("RequestDonation", (request, tx) => guilds.RequestDonation(tx, request.GuildDonationItemId));
        dispatcher.Map<GuildDonateRequest>("/client.api.Guild/Donate", (request, tx) => guilds.Donate(tx, request.PublicUserId));
        dispatcher.Map<Empty>("/client.api.Guild/ReceiveDonation", (_, tx) => guilds.ReceiveDonation(tx));
        dispatcher.Map<GuildUpdateLeaderMessageReactionRequest>("/client.api.Guild/UpdateLeaderMessageReaction", (request, tx) => guilds.React(tx, request.GuildReactionIds));

        void Do<T>(string method, Action<T, UserTransaction> action) where T : class, IMessage<T>, new()
        {
            dispatcher.Map<T>("/client.api.Guild/" + method, (request, tx) =>
            {
                action(request, tx);
                return null;
            });
        }
    }
}
