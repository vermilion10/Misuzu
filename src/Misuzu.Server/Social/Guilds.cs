using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Google.Protobuf.WellKnownTypes;
using Misuzu.Server.State;
using HomeInfo = Campus.Common.Proto.Client.Api.GuildTopResponse.Types.HomeInfo;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Social;

public sealed class Guilds(MasterStore master, PlayerDirectory players, Friends friends, GuildCatalog catalog, Func<UserTransaction, SimpleProfile> self)
{
    private const string GuildTable = "Guild";
    private const string StateTable = "GuildState";
    private const string RequestTable = "GuildRequest";
    private const string OwnDonationTable = "GuildOwnDonation";
    private const string MemberRequestTable = "GuildMemberRequest";
    private const string ArrivalTable = "GuildArrival";
    private const string NoticeTable = "GuildNotice";
    private const string FriendCoin = "item-friend_coin";
    private const int FriendCoinsPerDonation = 5;
    private const long Minute = 60_000;
    private const long Hour = 60 * Minute;
    private const long DayLength = 24 * Hour;
    private const long FirstArrival = 5 * Minute;
    private const long ArrivalInterval = 30 * Minute;

    private Master.Setting Setting => master.All<Master.Setting>().First();

    private long RequestLength => Setting.GuildRestrictDonationRequestHour * Hour;

    public GuildTopResponse Top(UserTransaction tx)
    {
        RefreshDailyCount(tx);
        var circle = Current(tx);
        Arrive(tx, circle);
        var notice = tx.FindLocal<Int32Value>(NoticeTable, "notice");
        if (notice is not null)
        {
            tx.DeleteLocal(NoticeTable, "notice");
        }
        var response = new GuildTopResponse { NotificationType = (GuildNotificationType)(notice?.Value ?? 0) };
        if (circle is null)
        {
            response.List.AddRange(Open(tx).Select(Info));
            response.JoinRequestList.AddRange(Requested(tx).Select(Info));
            return response;
        }
        var received = Close(tx);
        var home = circle.Clone();
        home.MemberList.Clear();
        home.MemberList.AddRange(Members(tx, circle));
        home.JoinRequestList.Clear();
        home.JoinRequestList.AddRange(Applicants(tx, circle));
        home.DonationRequestList.AddRange(Donations(tx, home.MemberList));
        home.ReceivedDonationInfo = received;
        response.HomeInfo = home;
        if (circle.IsLeaderMessageUpdated)
        {
            circle.IsLeaderMessageUpdated = false;
            Save(tx, circle);
        }
        return friends.MarkBlocked(tx, response);
    }

    public GuildSearchResponse Search(UserTransaction tx, GuildSearchRequest request)
    {
        RequireNoCircle(tx);
        var response = new GuildSearchResponse();
        response.List.AddRange(Open(tx).Select(Info)
            .Where(i => request.SearchByAutoApprove == request.SearchByManualApprove || i.IsAutoApproveJoinRequest == request.SearchByAutoApprove)
            .Where(i => request.ActivityPolicyTypes.Count == 0 || request.ActivityPolicyTypes.Contains(i.ActivityPolicyType))
            .Where(i => request.MemberCountRangeTypes.Count == 0 || request.MemberCountRangeTypes.Contains(i.MemberCountRangeType)));
        return response;
    }

    public GuildGetResponse Get(UserTransaction tx, string publicGuildId)
    {
        RequireNoCircle(tx);
        return new GuildGetResponse { Info = Info(Find(tx, publicGuildId.Trim().ToUpperInvariant()) ?? throw Unknown(publicGuildId)) };
    }

    public GuildListJoinRequestResponse ListRequests(UserTransaction tx)
    {
        RequireNoCircle(tx);
        var response = new GuildListJoinRequestResponse();
        response.List.AddRange(Requested(tx).Select(Info));
        return response;
    }

    public void Apply(UserTransaction tx, string publicGuildId)
    {
        RequireNoCircle(tx);
        var circle = Find(tx, publicGuildId) ?? throw Unknown(publicGuildId);
        if (Waiting(tx, TimeType.GuildJoinableTime))
        {
            throw Changed("joining is still restricted", "まだサークルに加入できません");
        }
        if (circle.MemberList.Count >= Setting.GuildMemberLimitCount)
        {
            throw Changed($"circle {publicGuildId} is full", "メンバーが上限に達しています");
        }
        if (circle.IsAutoApproveJoinRequest)
        {
            Enter(tx, circle, GuildRoleType.Member);
            return;
        }
        if (tx.FindLocal<GuildDonationInfo>(RequestTable, publicGuildId) is not null)
        {
            return;
        }
        if (tx.AllLocal<GuildDonationInfo>(RequestTable).Count >= Setting.GuildJoinRequestLimitCount)
        {
            throw Changed("too many join requests", "加入申請数が上限に達しています");
        }
        tx.PutLocal(RequestTable, new GuildDonationInfo { PublicUserId = publicGuildId, DonatedTime = Now(tx) }, publicGuildId);
    }

    public void CancelRequest(UserTransaction tx, string publicGuildId)
    {
        RequireNoCircle(tx);
        tx.DeleteLocal(RequestTable, publicGuildId);
    }

    public void Establish(UserTransaction tx, GuildEstablishRequest request)
    {
        RequireNoCircle(tx);
        if (Waiting(tx, TimeType.GuildEstablishableTime))
        {
            throw new GameErrorException(ErrorCode.DataUpdated, "founding a circle is still restricted", "continue_dialog", "まだサークルを設立できません");
        }
        var now = Now(tx);
        var circle = new HomeInfo
        {
            PublicGuildId = GuildCatalog.Id(GuildCatalog.Hash("founded", now, Self(tx))),
            LeaderMessage = "サークルを設立しました！",
            LeaderMessageEditedTime = now,
            LeaderMessageBySystem = true,
        };
        Describe(tx, circle, request.Name, request.Description, request.IsAutoApproveJoinRequest, request.ActivityPolicyType, request.AchievementId);
        Enter(tx, circle, GuildRoleType.Leader);
        tx.PutLocal(ArrivalTable, new Int64Value { Value = now + FirstArrival }, circle.PublicGuildId);
        tx.Put(new UserTime { TimeType = TimeType.GuildEstablishableTime, DataOfTime = now + Setting.GuildRestrictEstablishHour * Hour });
    }

    public void EditDetail(UserTransaction tx, GuildEditDetailRequest request)
    {
        var circle = RequireLeader(tx);
        Describe(tx, circle, request.Name, request.Description, request.IsAutoApproveJoinRequest, request.ActivityPolicyType, request.AchievementId);
        if (circle.IsAutoApproveJoinRequest)
        {
            AdmitWaiting(circle);
        }
        Save(tx, circle);
    }

    public void EditMessage(UserTransaction tx, string message)
    {
        var circle = RequireLeader(tx);
        circle.LeaderMessage = GuildCatalog.Cut(message, Setting.GuildLeaderMessageLengthLimit);
        circle.LeaderMessageEditedTime = Now(tx);
        circle.LeaderMessageBySystem = false;
        circle.LeaderMessageReactionList.Clear();
        Save(tx, circle);
    }

    public GuildUpdateLeaderMessageReactionResponse React(UserTransaction tx, IReadOnlyCollection<string> reactionIds)
    {
        var circle = Require(tx);
        var me = Self(tx);
        var wanted = reactionIds.Distinct(StringComparer.Ordinal).ToList();
        foreach (var id in wanted)
        {
            if (master.Find<Master.GuildReaction>(id) is null)
            {
                throw GameErrorException.NotFound($"reaction {id}");
            }
        }
        foreach (var reaction in circle.LeaderMessageReactionList.ToList())
        {
            var keep = wanted.Remove(reaction.ReactionId);
            if (keep && !reaction.PublicUserIds.Contains(me))
            {
                reaction.PublicUserIds.Add(me);
            }
            else if (!keep)
            {
                reaction.PublicUserIds.Remove(me);
            }
            reaction.IsReacted = keep;
            if (reaction.PublicUserIds.Count == 0)
            {
                circle.LeaderMessageReactionList.Remove(reaction);
            }
        }
        foreach (var id in wanted)
        {
            var reaction = new GuildReactionInfo { ReactionId = id, IsReacted = true };
            reaction.PublicUserIds.Add(me);
            circle.LeaderMessageReactionList.Add(reaction);
        }
        Save(tx, circle);
        var response = new GuildUpdateLeaderMessageReactionResponse();
        response.ReactionList.AddRange(circle.LeaderMessageReactionList);
        return response;
    }

    public GuildListMemberResponse ListMembers(UserTransaction tx)
    {
        var circle = Require(tx);
        Arrive(tx, circle);
        var response = new GuildListMemberResponse();
        response.List.AddRange(Members(tx, circle));
        response.JoinRequestList.AddRange(Applicants(tx, circle));
        return friends.MarkBlocked(tx, response);
    }

    public void Approve(UserTransaction tx, string publicUserId)
    {
        var circle = RequireLeader(tx);
        var applicant = circle.JoinRequestList.FirstOrDefault(m => m.Profile.PublicUserId == publicUserId);
        if (applicant is null || circle.MemberList.Count >= Setting.GuildMemberLimitCount)
        {
            throw Changed($"{publicUserId} cannot be approved", "情報が更新されました");
        }
        circle.JoinRequestList.Remove(applicant);
        circle.MemberList.Add(GuildCatalog.Member(publicUserId, GuildRoleType.Member));
        Save(tx, circle);
    }

    public void Reject(UserTransaction tx, IReadOnlyCollection<string> publicUserIds)
    {
        var circle = RequireLeader(tx);
        Drop(circle.JoinRequestList, m => publicUserIds.Contains(m.Profile.PublicUserId));
        Save(tx, circle);
    }

    public void Dismiss(UserTransaction tx, string publicUserId)
    {
        var circle = RequireLeader(tx);
        Drop(circle.MemberList, m => m.RoleType != GuildRoleType.Leader && m.Profile.PublicUserId == publicUserId);
        Save(tx, circle);
    }

    public void ChangeLeader(UserTransaction tx, string publicUserId)
    {
        var circle = RequireLeader(tx);
        var next = circle.MemberList.FirstOrDefault(m => m.Profile.PublicUserId == publicUserId) ?? throw Changed($"{publicUserId} is not a member", "情報が更新されました");
        foreach (var member in circle.MemberList)
        {
            member.RoleType = GuildRoleType.Member;
        }
        next.RoleType = GuildRoleType.Leader;
        AdmitWaiting(circle);
        Save(tx, circle);
    }

    public void Leave(UserTransaction tx)
    {
        var circle = Require(tx);
        var me = Self(tx);
        if (IsLeader(circle, me))
        {
            throw new GameErrorException(ErrorCode.DataUpdated, "the leader cannot leave the circle", "continue_dialog", "リーダーは脱退できません");
        }
        Drop(circle.MemberList, m => m.Profile.PublicUserId == me);
        foreach (var reaction in circle.LeaderMessageReactionList.ToList())
        {
            reaction.IsReacted = false;
            reaction.PublicUserIds.Remove(me);
            if (reaction.PublicUserIds.Count == 0)
            {
                circle.LeaderMessageReactionList.Remove(reaction);
            }
        }
        Save(tx, circle);
        Exit(tx);
    }

    public void Dissolve(UserTransaction tx)
    {
        var circle = RequireLeader(tx);
        tx.DeleteLocal(GuildTable, circle.PublicGuildId);
        tx.DeleteLocal(ArrivalTable, circle.PublicGuildId);
        Exit(tx);
    }

    public GuildListDonationRequestResponse ListDonations(UserTransaction tx)
    {
        var circle = Require(tx);
        RefreshDailyCount(tx);
        var response = new GuildListDonationRequestResponse();
        response.MemberList.AddRange(Members(tx, circle));
        response.RequestList.AddRange(Donations(tx, response.MemberList));
        return friends.MarkBlocked(tx, response);
    }

    public void RequestDonation(UserTransaction tx, string itemId)
    {
        Require(tx);
        if (master.Find<Master.GuildDonationItem>(itemId) is null)
        {
            throw GameErrorException.NotFound($"donation item {itemId}");
        }
        if (Finished(tx) is { ReceivableCount: > 0 })
        {
            throw Changed("the last request still holds donations", "前回の寄付を受け取ります");
        }
        Close(tx);
        if (OwnDonation(tx) is not null || Waiting(tx, TimeType.GuildDonationRequestableTime))
        {
            throw Changed("a donation request is still open", "まだリクエストできません");
        }
        var end = Now(tx) + RequestLength;
        tx.PutLocal(OwnDonationTable, new DonationRequest { PublicUserId = Self(tx), GuildDonationItemId = itemId, EndTime = end }, "own");
        tx.Put(new UserTime { TimeType = TimeType.GuildDonationRequestableTime, DataOfTime = end });
        tx.Track(MissionType.IncrementGuildDonationRequestCount, 1);
    }

    public GuildDonateResponse Donate(UserTransaction tx, string publicUserId)
    {
        var circle = Require(tx);
        var me = Self(tx);
        var stored = tx.FindLocal<DonationRequest>(MemberRequestTable, publicUserId);
        var request = stored is not null && stored.EndTime > Now(tx) && publicUserId != me && circle.MemberList.Any(m => m.Profile.PublicUserId == publicUserId) ? Visible(stored, Now(tx)) : null;
        if (stored is null || request is null || request.DonationList.Count >= Setting.GuildDonationRequestReceiveMaxQuantity || request.DonationList.Any(d => d.PublicUserId == me)
            || Counters.DailyCount(tx, CountType.GuildDonation) >= Setting.GuildDonationLimitCount || Owned(tx, request.GuildDonationItemId) < 1)
        {
            throw Changed($"cannot donate to {publicUserId}", "情報が更新されました");
        }
        Inventory.Consume(tx, request.GuildDonationItemId, 1);
        var count = Counters.Increment(tx, CountType.GuildDonation);
        stored.DonationList.Add(new GuildDonationInfo { PublicUserId = me, DonatedTime = count.UpdatedTime, UserName = tx.Single<UserProfile>().Name });
        tx.PutLocal(MemberRequestTable, stored, publicUserId);
        tx.Track(MissionType.IncrementGuildDonationCount, 1);
        var response = new GuildDonateResponse();
        response.RewardResults.Add(Grants.Item(tx, FriendCoin, FriendCoinsPerDonation));
        return response;
    }

    public GuildReceiveDonationResponse ReceiveDonation(UserTransaction tx)
    {
        Require(tx);
        var own = OwnDonation(tx) ?? throw Dismissed("no open donation request");
        var response = new GuildReceiveDonationResponse { GuildDonationItemId = own.GuildDonationItemId, TotalDonationCount = own.DonationList.Count };
        response.List.AddRange(Collect(tx, own));
        tx.PutLocal(OwnDonationTable, own, "own");
        return response;
    }

    public bool HasNews(UserTransaction tx)
    {
        if (Current(tx) is not { } circle)
        {
            return false;
        }
        Arrive(tx, circle);
        if (circle.IsLeaderMessageUpdated || OwnDonation(tx)?.ReceivableCount > 0 || tx.FindLocal<Int32Value>(NoticeTable, "notice") is not null)
        {
            return true;
        }
        var me = Self(tx);
        if (IsLeader(circle, me) && circle.JoinRequestList.Count > 0)
        {
            return true;
        }
        return Counters.DailyCount(tx, CountType.GuildDonation) < Setting.GuildDonationLimitCount
            && MemberDonations(tx, Members(tx, circle)).Any(r => r.DonationList.Count < Setting.GuildDonationRequestReceiveMaxQuantity
                && r.DonationList.All(d => d.PublicUserId != me) && Owned(tx, r.GuildDonationItemId) > 0);
    }

    public string NameFor(UserTransaction tx, string publicUserId, string recordedName)
    {
        var circle = Current(tx);
        if (circle is not null && circle.MemberList.Any(m => m.Profile.PublicUserId == publicUserId))
        {
            return circle.Name;
        }
        if (publicUserId == Self(tx))
        {
            return "";
        }
        if (tx.AllLocal<HomeInfo>(GuildTable).FirstOrDefault(c => c.MemberList.Any(m => m.Profile.PublicUserId == publicUserId)) is { } left)
        {
            return left.Name;
        }
        return recordedName.Length > 0 || catalog.CircleOf(publicUserId) is not { } id || Find(tx, id) is not { } other || other.MemberList.All(m => m.Profile.PublicUserId != publicUserId)
            ? recordedName
            : other.Name;
    }

    public static void ResetWaits(UserTransaction tx)
    {
        var past = tx.Now.ToUnixTimeMilliseconds() - 1000;
        foreach (var type in new[] { TimeType.GuildJoinableTime, TimeType.GuildEstablishableTime, TimeType.GuildDonationRequestableTime })
        {
            if (tx.Find<UserTime>(type) is { } time && time.DataOfTime > past)
            {
                time.DataOfTime = past;
                tx.Put(time);
            }
        }
        if (OwnDonation(tx) is { } own && own.EndTime > past)
        {
            own.EndTime = past;
            tx.PutLocal(OwnDonationTable, own, "own");
        }
        if (tx.Find<UserCount>(CountType.GuildDonation) is { DailyCount: > 0 } count)
        {
            count.DailyCount = 0;
            tx.Put(count);
        }
    }

    private HomeInfo? Current(UserTransaction tx)
    {
        Seed(tx);
        var id = tx.FindLocal<StringValue>(StateTable, "current")?.Value ?? "";
        if (id.Length > 0 && tx.FindLocal<HomeInfo>(GuildTable, id) is { } circle)
        {
            CollectGifts(tx, circle);
            return circle;
        }
        foreach (var request in tx.AllLocal<GuildDonationInfo>(RequestTable).OrderBy(r => r.DonatedTime))
        {
            var answer = request.DonatedTime + (5 + (long)(GuildCatalog.Hash("answer", request.PublicUserId, request.DonatedTime) % 40)) * Minute;
            if (Find(tx, request.PublicUserId) is not { } joined)
            {
                tx.DeleteLocal(RequestTable, request.PublicUserId);
                continue;
            }
            if (answer > Now(tx) || joined.MemberList.Count >= Setting.GuildMemberLimitCount)
            {
                continue;
            }
            Enter(tx, joined, GuildRoleType.Member);
            tx.PutLocal(NoticeTable, new Int32Value { Value = (int)GuildNotificationType.Join }, "notice");
            return joined;
        }
        return null;
    }

    private void Seed(UserTransaction tx)
    {
        if (tx.FindLocal<StringValue>(StateTable, "current") is not null)
        {
            return;
        }
        var current = "";
        if (tx.Single<UserGuild>().JoinType == GuildJoinType.Joined)
        {
            if (catalog.Recorded is { } recorded && recorded.MemberList.Any(m => m.RoleType == GuildRoleType.Leader))
            {
                if (recorded.MemberList.All(m => m.Profile.PublicUserId != Self(tx)))
                {
                    recorded.MemberList.Add(GuildCatalog.Member(Self(tx), GuildRoleType.Member));
                }
                Save(tx, recorded);
                current = recorded.PublicGuildId;
            }
            else
            {
                tx.Put(new UserGuild { JoinType = GuildJoinType.NotJoined });
            }
        }
        tx.PutLocal(StateTable, new StringValue { Value = current }, "current");
    }

    private void Enter(UserTransaction tx, HomeInfo circle, GuildRoleType role)
    {
        circle.MemberList.Add(GuildCatalog.Member(Self(tx), role));
        circle.IsLeaderMessageUpdated = role != GuildRoleType.Leader;
        Save(tx, circle);
        tx.PutLocal(StateTable, new StringValue { Value = circle.PublicGuildId }, "current");
        foreach (var request in tx.AllLocal<GuildDonationInfo>(RequestTable))
        {
            tx.DeleteLocal(RequestTable, request.PublicUserId);
        }
        tx.Put(new UserGuild { JoinType = GuildJoinType.Joined });
        if (Waiting(tx, TimeType.GuildJoinableTime))
        {
            tx.Put(new UserTime { TimeType = TimeType.GuildJoinableTime, DataOfTime = Now(tx) - 1000 });
        }
    }

    private void Exit(UserTransaction tx)
    {
        if (OwnDonation(tx) is { } own)
        {
            Collect(tx, own);
            tx.DeleteLocal(OwnDonationTable, "own");
        }
        tx.PutLocal(StateTable, new StringValue(), "current");
        tx.DeleteLocal(NoticeTable, "notice");
        tx.Put(new UserGuild { JoinType = GuildJoinType.NotJoined });
        tx.Put(new UserTime { TimeType = TimeType.GuildJoinableTime, DataOfTime = Now(tx) + Setting.GuildRestrictJoinHour * Hour });
    }

    private void AdmitWaiting(HomeInfo circle)
    {
        var room = Math.Max(0, Setting.GuildMemberLimitCount - circle.MemberList.Count);
        circle.MemberList.AddRange(circle.JoinRequestList.Take(room).Select(m => GuildCatalog.Member(m.Profile.PublicUserId, GuildRoleType.Member)));
        circle.JoinRequestList.Clear();
    }

    private void Arrive(UserTransaction tx, HomeInfo? circle)
    {
        var now = Now(tx);
        if (circle is null || !IsLeader(circle, Self(tx)) || tx.FindLocal<Int64Value>(ArrivalTable, circle.PublicGuildId) is not { } next || next.Value > now)
        {
            return;
        }
        var present = tx.AllLocal<HomeInfo>(GuildTable).Append(circle).SelectMany(c => c.MemberList.Concat(c.JoinRequestList)).Select(m => m.Profile.PublicUserId).ToHashSet(StringComparer.Ordinal);
        while (next.Value <= now)
        {
            var automatic = circle.IsAutoApproveJoinRequest;
            var newcomer = automatic && circle.MemberList.Count >= Setting.GuildMemberLimitCount || !automatic && circle.JoinRequestList.Count >= Setting.GuildJoinRequestReceiveLimitCount
                ? null
                : catalog.FreePlayers.Where(id => !present.Contains(id)).MinBy(id => GuildCatalog.Hash("arrival", circle.PublicGuildId, next.Value, id));
            if (newcomer is null)
            {
                next.Value = now + ArrivalInterval;
                break;
            }
            present.Add(newcomer);
            (automatic ? circle.MemberList : circle.JoinRequestList).Add(GuildCatalog.Member(newcomer, automatic ? GuildRoleType.Member : GuildRoleType.JoinRequester));
            next.Value += ArrivalInterval;
        }
        tx.PutLocal(ArrivalTable, next, circle.PublicGuildId);
        Save(tx, circle);
    }

    private void CollectGifts(UserTransaction tx, HomeInfo circle)
    {
        if (OwnDonation(tx) is not { } own)
        {
            return;
        }
        var me = Self(tx);
        var start = own.EndTime - RequestLength;
        var seed = GuildCatalog.Hash("gifts", me, own.EndTime);
        var target = Math.Min(Setting.GuildDonationRequestReceiveMaxQuantity, 4 + (int)(seed % 7));
        var before = own.DonationList.Count;
        while (own.DonationList.Count < target)
        {
            var time = start + (own.DonationList.Count + 1) * RequestLength / (target + 1);
            var donor = time > Now(tx) ? null : circle.MemberList.Select(m => m.Profile.PublicUserId)
                .Where(id => id != me && own.DonationList.All(d => d.PublicUserId != id))
                .OrderBy(id => GuildCatalog.Hash("giver", own.EndTime, id)).Select(players.Find).FirstOrDefault(p => p is not null);
            if (donor is null)
            {
                break;
            }
            own.DonationList.Add(new GuildDonationInfo { PublicUserId = donor.PublicUserId, DonatedTime = time, UserName = donor.Name });
            own.ReceivableCount++;
        }
        if (own.DonationList.Count != before)
        {
            tx.PutLocal(OwnDonationTable, own, "own");
        }
    }

    private DonationRequest? Finished(UserTransaction tx) => OwnDonation(tx) is { } own && (own.EndTime <= Now(tx) || own.DonationList.Count >= Setting.GuildDonationRequestReceiveMaxQuantity) ? own : null;

    private HomeInfo.Types.ReceivedDonationInfo? Close(UserTransaction tx)
    {
        if (Finished(tx) is not { } own)
        {
            return null;
        }
        tx.DeleteLocal(OwnDonationTable, "own");
        if (own.ReceivableCount == 0)
        {
            return null;
        }
        var info = new HomeInfo.Types.ReceivedDonationInfo { GuildDonationItemId = own.GuildDonationItemId, TotalDonationCount = own.DonationList.Count };
        info.DonationList.AddRange(Collect(tx, own));
        return info;
    }

    private static List<GuildDonationInfo> Collect(UserTransaction tx, DonationRequest own)
    {
        var fresh = own.DonationList.Skip(own.DonationList.Count - own.ReceivableCount).Select(d => d.Clone()).ToList();
        if (fresh.Count > 0)
        {
            Grants.Item(tx, own.GuildDonationItemId, fresh.Count);
            own.ReceivableCount = 0;
        }
        return fresh;
    }

    private IEnumerable<DonationRequest> Donations(UserTransaction tx, IReadOnlyCollection<GuildMemberInfo> members)
    {
        var requests = MemberDonations(tx, members).OrderByDescending(r => r.EndTime);
        return OwnDonation(tx) is { } own && own.EndTime > Now(tx) ? requests.Prepend(own) : requests;
    }

    private List<DonationRequest> MemberDonations(UserTransaction tx, IReadOnlyCollection<GuildMemberInfo> members)
    {
        var now = Now(tx);
        var me = Self(tx);
        var stored = new Dictionary<string, DonationRequest>(StringComparer.Ordinal);
        foreach (var row in tx.AllLocal<DonationRequest>(MemberRequestTable))
        {
            if (row.EndTime > now)
            {
                stored[row.PublicUserId] = row;
            }
            else
            {
                tx.DeleteLocal(MemberRequestTable, row.PublicUserId);
            }
        }
        var items = master.All<Master.GuildDonationItem>().OrderBy(i => i.Order).ToList();
        var active = members.Select(m => m.Profile).Where(p => p.PublicUserId != me && p.LastLoginTime > now - 7 * DayLength).ToList();
        foreach (var member in active.Where(p => !stored.ContainsKey(p.PublicUserId)))
        {
            var id = member.PublicUserId;
            var offset = (long)(GuildCatalog.Hash("offset", id) % (ulong)RequestLength);
            var start = now - (now - offset) % RequestLength;
            var seed = GuildCatalog.Hash("request", id, start);
            if (seed % 4 != 0)
            {
                continue;
            }
            var request = new DonationRequest { PublicUserId = id, GuildDonationItemId = items[(int)(seed / 4 % (ulong)items.Count)].ItemId, EndTime = start + RequestLength };
            request.DonationList.AddRange(active.Where(p => p.PublicUserId != id).OrderBy(p => GuildCatalog.Hash("donor", id, start, p.PublicUserId)).Take((int)(seed / 100 % 6))
                .Select(p => new GuildDonationInfo { PublicUserId = p.PublicUserId, UserName = p.Name, DonatedTime = start + (long)(GuildCatalog.Hash("moment", id, start, p.PublicUserId) % (ulong)RequestLength) }));
            tx.PutLocal(MemberRequestTable, request, id);
            stored[id] = request;
        }
        return members.Select(m => stored.GetValueOrDefault(m.Profile.PublicUserId)).OfType<DonationRequest>().Where(r => r.PublicUserId != me).Select(r => Visible(r, now)).ToList();
    }

    private static DonationRequest Visible(DonationRequest request, long now)
    {
        var view = request.Clone();
        view.DonationList.Clear();
        view.DonationList.AddRange(request.DonationList.Where(d => d.DonatedTime <= now).OrderBy(d => d.DonatedTime));
        return view;
    }

    private IReadOnlyCollection<GuildMemberInfo> Members(UserTransaction tx, HomeInfo circle) => Hydrate(tx, circle.MemberList).OrderByDescending(m => m.Profile.Level).ToList();

    private IEnumerable<GuildMemberInfo> Applicants(UserTransaction tx, HomeInfo circle) => IsLeader(circle, Self(tx)) ? Hydrate(tx, circle.JoinRequestList) : [];

    private IEnumerable<GuildMemberInfo> Hydrate(UserTransaction tx, IEnumerable<GuildMemberInfo> members)
    {
        var me = Self(tx);
        var (follows, followers) = friends.Relations(tx);
        var profiles = members.DistinctBy(m => m.Profile.PublicUserId).Select(m => (Member: m, Profile: players.Find(m.Profile.PublicUserId))).ToList();
        var newest = profiles.Where(p => p.Member.Profile.PublicUserId != me).Select(p => p.Profile?.LastLoginTime ?? 0).DefaultIfEmpty(0).Max();
        var shift = Math.Max(0, (Now(tx) - newest) / DayLength) * DayLength;
        foreach (var (member, known) in profiles)
        {
            var id = member.Profile.PublicUserId;
            if (id == me)
            {
                yield return new GuildMemberInfo { Profile = self(tx), RoleType = member.RoleType };
                continue;
            }
            var profile = known ?? new SimpleProfile { PublicUserId = id, Name = id, Level = 1, Meishi = new Meishi { PublicUserId = id, MeishiBase = new MeishiBase() } };
            if (profile.LastLoginTime > 0)
            {
                profile.LastLoginTime += shift;
            }
            yield return new GuildMemberInfo { Profile = profile, RoleType = member.RoleType, IsFollowing = follows.Contains(id), IsFollower = followers.Contains(id) };
        }
    }

    private IEnumerable<HomeInfo> Open(UserTransaction tx)
    {
        var stored = tx.AllLocal<HomeInfo>(GuildTable);
        var known = stored.Select(c => c.PublicGuildId).ToHashSet(StringComparer.Ordinal);
        return stored.Concat(catalog.Circles.Where(c => !known.Contains(c.PublicGuildId)));
    }

    private IEnumerable<HomeInfo> Requested(UserTransaction tx) => tx.AllLocal<GuildDonationInfo>(RequestTable).Select(r => Find(tx, r.PublicUserId)).OfType<HomeInfo>();

    private HomeInfo? Find(UserTransaction tx, string publicGuildId) => tx.FindLocal<HomeInfo>(GuildTable, publicGuildId) ?? catalog.Find(publicGuildId);

    private GuildInfo Info(HomeInfo circle)
    {
        var third = Math.Max(1, Setting.GuildMemberLimitCount / 3);
        return new GuildInfo
        {
            PublicGuildId = circle.PublicGuildId,
            Name = circle.Name,
            Achievement = circle.Achievement,
            MemberCount = circle.MemberList.Count,
            JoinRequestCount = circle.JoinRequestList.Count,
            IsAutoApproveJoinRequest = circle.IsAutoApproveJoinRequest,
            ActivityPolicyType = circle.ActivityPolicyType,
            Description = circle.Description,
            MemberCountRangeType = (GuildSearchMemberCountRangeType)Math.Clamp(1 + (circle.MemberList.Count - 1) / third, 1, 3),
        };
    }

    private void Describe(UserTransaction tx, HomeInfo circle, string name, string description, bool automatic, GuildActivityPolicyType policy, string achievementId)
    {
        if (string.IsNullOrWhiteSpace(name) || policy is < GuildActivityPolicyType._1 or > GuildActivityPolicyType._6)
        {
            throw GameErrorException.Invalid($"circle name '{name}' or policy {policy}");
        }
        var id = achievementId.Length > 0 ? achievementId : Setting.InitialAchievementID;
        var steps = master.All<Master.AchievementProgress>().Where(a => a.AchievementId == id).Select(a => a.Threshold).ToList();
        if (steps.Count == 0)
        {
            throw GameErrorException.NotFound($"achievement {id}");
        }
        circle.Name = GuildCatalog.Cut(name, Setting.GuildNameLengthLimit);
        circle.Description = GuildCatalog.Cut(description, Setting.GuildDescriptionLengthLimit);
        circle.IsAutoApproveJoinRequest = automatic;
        circle.ActivityPolicyType = policy;
        circle.Achievement = new Achievement { AchievementId = id, Threshold = tx.Find<UserMission>(id)?.ReceivedThresholds.Select(t => (int)t).Where(t => steps.Contains(t)).DefaultIfEmpty(steps.Min()).Max() ?? steps.Min() };
    }

    private void RefreshDailyCount(UserTransaction tx)
    {
        if (tx.Find<UserCount>(CountType.GuildDonation) is { DailyCount: > 0 } count && Counters.DailyCount(tx, CountType.GuildDonation) == 0)
        {
            count.DailyCount = 0;
            tx.Put(count);
        }
    }

    private HomeInfo Require(UserTransaction tx) => Current(tx) ?? throw Dismissed("not in a circle");

    private HomeInfo RequireLeader(UserTransaction tx)
    {
        var circle = Require(tx);
        return IsLeader(circle, Self(tx)) ? circle : throw Changed("only the leader can do this", "リーダーのみ操作できます");
    }

    private void RequireNoCircle(UserTransaction tx)
    {
        if (Current(tx) is not null)
        {
            throw new GameErrorException(ErrorCode.GuildAlreadyJoined, "already in a circle", "continue_toast", "すでにサークルに加入しています");
        }
    }

    private static GameErrorException Unknown(string publicGuildId) => new(ErrorCode.GuildNotFound, $"circle {publicGuildId} not found", "continue_toast", "サークルが見つかりませんでした");

    private static GameErrorException Dismissed(string detail) => new(ErrorCode.GuildDismiss, detail, "continue_toast", "サークルに加入していません");

    private static GameErrorException Changed(string detail, string message) => new(ErrorCode.DataUpdated, detail, "continue_toast", message);

    private static bool IsLeader(HomeInfo circle, string publicUserId) => circle.MemberList.Any(m => m.RoleType == GuildRoleType.Leader && m.Profile.PublicUserId == publicUserId);

    private static void Drop(IList<GuildMemberInfo> members, Func<GuildMemberInfo, bool> match)
    {
        foreach (var member in members.Where(match).ToList())
        {
            members.Remove(member);
        }
    }

    private static void Save(UserTransaction tx, HomeInfo circle) => tx.PutLocal(GuildTable, circle, circle.PublicGuildId);

    private static DonationRequest? OwnDonation(UserTransaction tx) => tx.FindLocal<DonationRequest>(OwnDonationTable, "own");

    private static bool Waiting(UserTransaction tx, TimeType type) => tx.Find<UserTime>(type)?.DataOfTime > Now(tx);

    private static long Owned(UserTransaction tx, string itemId) => tx.All<UserItem>().Where(i => i.ItemId == itemId && (i.ExpiryTime == 0 || i.ExpiryTime > Now(tx))).Sum(i => i.Quantity);

    private static string Self(UserTransaction tx) => tx.Single<User>().PublicUserId;

    private static long Now(UserTransaction tx) => tx.Now.ToUnixTimeMilliseconds();
}
