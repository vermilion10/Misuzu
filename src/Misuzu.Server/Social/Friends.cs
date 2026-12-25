using System.Collections;
using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Google.Protobuf.WellKnownTypes;
using Misuzu.Server.State;
using Follow = Campus.Common.Proto.Client.Api.MeishiListFollowResponse.Types.Follow;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Social;

public sealed class Friends(MasterStore master, ReplayStore replay, PlayerDirectory players)
{
    private const string FollowTable = "FriendFollow";
    private const string FollowerTable = "FriendFollower";
    private const string CardTable = "MeishiFollow";
    private const string BlockTable = "UserBlock";
    private const string SeedTable = "FriendSeed";
    private const int SuggestionCount = 100;

    private Master.Setting Setting => master.All<Master.Setting>().First();

    public FriendListResponse List(UserTransaction tx)
    {
        Seed(tx);
        var follows = Ids(tx, FollowTable);
        var followers = Ids(tx, FollowerTable);
        var response = new FriendListResponse();
        response.FriendList.AddRange(Infos(tx, follows, follows, followers));
        response.FollowerList.AddRange(Infos(tx, followers, follows, followers));
        response.SuggestionList.AddRange(Suggestions(tx, follows, followers, 0));
        return response;
    }

    public FriendListSuggestionResponse ListSuggestion(UserTransaction tx)
    {
        Seed(tx);
        var response = new FriendListSuggestionResponse();
        response.List.AddRange(Suggestions(tx, Ids(tx, FollowTable), Ids(tx, FollowerTable), 1));
        return response;
    }

    public void FollowPlayer(UserTransaction tx, string publicUserId)
    {
        Seed(tx);
        Require(tx, publicUserId);
        var follows = Ids(tx, FollowTable);
        if (follows.Contains(publicUserId))
        {
            return;
        }
        if (follows.Count >= FollowLimit(tx))
        {
            throw new GameErrorException(ErrorCode.FriendFollowCountLimitExceeded, "follow limit reached");
        }
        Add(tx, FollowTable, publicUserId);
        tx.MissionRefresh = true;
    }

    public void Unfollow(UserTransaction tx, IEnumerable<string> publicUserIds) => Remove(tx, FollowTable, publicUserIds);

    public void DeleteFollowers(UserTransaction tx, IEnumerable<string> publicUserIds) => Remove(tx, FollowerTable, publicUserIds);

    public MeishiListFollowResponse Cards(UserTransaction tx)
    {
        Seed(tx);
        var blocked = Ids(tx, BlockTable);
        var response = new MeishiListFollowResponse();
        foreach (var card in tx.AllLocal<Follow>(CardTable))
        {
            card.IsBlocked = blocked.Contains(card.Meishi.PublicUserId);
            response.Follows.Add(card);
        }
        return response;
    }

    public void FollowCard(UserTransaction tx, string publicUserId)
    {
        Seed(tx);
        var player = Require(tx, publicUserId);
        if (tx.FindLocal<Follow>(CardTable, publicUserId) is not null)
        {
            throw new GameErrorException(ErrorCode.MeishiDuplicatedFollow, $"the card of {publicUserId} is already in the folder");
        }
        if (tx.AllLocal<Follow>(CardTable).Count >= Setting.MeishiFolderLimitCount)
        {
            throw new GameErrorException(ErrorCode.MeishiFollowCountLimitExceeded, "the card folder is full");
        }
        var meishi = player.Meishi.Clone();
        meishi.PublicUserId = publicUserId;
        tx.PutLocal(CardTable, new Follow { Meishi = meishi, FollowTime = tx.Now.ToUnixTimeMilliseconds(), LastLoginTime = player.LastLoginTime, UserName = player.Name }, publicUserId);
        Counters.Increment(tx, CountType.MeishiFollow);
        tx.MissionRefresh = true;
    }

    public void UnfollowCards(UserTransaction tx, IEnumerable<string> publicUserIds) => Remove(tx, CardTable, publicUserIds);

    public UserBlockListBlockResponse Blocks(UserTransaction tx)
    {
        var response = new UserBlockListBlockResponse();
        foreach (var id in Ids(tx, BlockTable))
        {
            if (players.Find(id) is { } profile)
            {
                profile.IsBlocked = true;
                response.BlockUserProfiles.Add(profile);
            }
        }
        return response;
    }

    public void Block(UserTransaction tx, string publicUserId)
    {
        Require(tx, publicUserId);
        var blocks = Ids(tx, BlockTable);
        if (blocks.Contains(publicUserId))
        {
            return;
        }
        if (blocks.Count >= Setting.UserBlockLimitCount)
        {
            throw new GameErrorException(ErrorCode.BlockCountLimitExceeded, "block limit reached");
        }
        Add(tx, BlockTable, publicUserId);
    }

    public void Unblock(UserTransaction tx, string publicUserId) => Remove(tx, BlockTable, [publicUserId]);

    public ProfileGetResponse Profile(UserTransaction tx, string publicUserId)
    {
        Seed(tx);
        var profile = players.Profile(publicUserId) ?? throw Unknown(publicUserId);
        var follows = Ids(tx, FollowTable);
        var following = follows.Contains(publicUserId);
        var follower = Ids(tx, FollowerTable).Contains(publicUserId);
        profile.FriendStatus = (following, follower) switch
        {
            (true, true) => FriendStatusType.MutualFollow,
            (true, false) => FriendStatusType.Follow,
            (false, true) => FriendStatusType.Follower,
            _ => FriendStatusType.None,
        };
        profile.Followable = !following && follows.Count < FollowLimit(tx);
        profile.IsBlocked = Ids(tx, BlockTable).Contains(publicUserId);
        return profile;
    }

    public MeishiGetResponse Card(UserTransaction tx, string publicUserId)
    {
        Seed(tx);
        var recorded = (replay.FindExact("/client.api.Meishi/Get", new MeishiGetRequest { PublicUserId = publicUserId }) as MeishiGetResponse)?.Meishi;
        return new MeishiGetResponse
        {
            Meishi = recorded?.Clone() ?? players.Profile(publicUserId)?.Meishi ?? tx.FindLocal<Follow>(CardTable, publicUserId)?.Meishi ?? throw Unknown(publicUserId),
            Followable = tx.FindLocal<Follow>(CardTable, publicUserId) is null && tx.AllLocal<Follow>(CardTable).Count < Setting.MeishiFolderLimitCount,
        };
    }

    public T MarkBlocked<T>(UserTransaction tx, T reply) where T : class, IMessage<T>, IDeepCloneable<T>
    {
        var blocked = Ids(tx, BlockTable);
        if (blocked.Count == 0)
        {
            return reply;
        }
        var copy = reply.Clone();
        Mark(copy, blocked);
        return copy;
    }

    private static void Mark(IMessage message, HashSet<string> blocked)
    {
        if (message is SimpleProfile profile)
        {
            profile.IsBlocked = blocked.Contains(profile.PublicUserId);
            return;
        }
        foreach (var field in message.Descriptor.Fields.InFieldNumberOrder().Where(f => !f.IsMap && f.FieldType == FieldType.Message))
        {
            var value = field.Accessor.GetValue(message);
            foreach (var child in value is IList list ? list.Cast<IMessage>() : value is IMessage single ? [single] : [])
            {
                Mark(child, blocked);
            }
        }
    }

    public long FollowCount(UserTransaction tx)
    {
        Seed(tx);
        return Ids(tx, FollowTable).Count;
    }

    public long FollowerCount(UserTransaction tx)
    {
        Seed(tx);
        return Ids(tx, FollowerTable).Count;
    }

    public (HashSet<string> Follows, HashSet<string> Followers) Relations(UserTransaction tx)
    {
        Seed(tx);
        return (Ids(tx, FollowTable), Ids(tx, FollowerTable));
    }

    private int FollowLimit(UserTransaction tx) => Setting.FriendBaseFollowLimitCount + tx.Single<UserProfile>().AdditionFollowLimitCount;

    private SimpleProfile Require(UserTransaction tx, string publicUserId)
    {
        if (publicUserId.Length == 0 || publicUserId == tx.Single<User>().PublicUserId)
        {
            throw GameErrorException.Invalid($"player {publicUserId}");
        }
        return players.Find(publicUserId) ?? throw Unknown(publicUserId);
    }

    private static GameErrorException Unknown(string publicUserId) => new(ErrorCode.UserNotFound, $"player {publicUserId} not found");

    private IEnumerable<FriendInfo> Infos(UserTransaction tx, IEnumerable<string> ids, HashSet<string> follows, HashSet<string> followers)
    {
        var blocked = Ids(tx, BlockTable);
        foreach (var id in ids)
        {
            if (players.Friend(id) is not { } info)
            {
                continue;
            }
            info.IsFriend = follows.Contains(id);
            info.IsFollower = followers.Contains(id);
            info.Profile.IsBlocked = blocked.Contains(id);
            yield return info;
        }
    }

    private IEnumerable<FriendInfo> Suggestions(UserTransaction tx, HashSet<string> follows, HashSet<string> followers, int page)
    {
        var self = tx.Single<User>().PublicUserId;
        var random = new Random(Counters.Day(tx.Now).DayOfYear);
        var ids = players.Known.Select(f => f.Profile.PublicUserId)
            .Where(id => id != self && !follows.Contains(id) && !followers.Contains(id))
            .Order(StringComparer.Ordinal).ToArray();
        random.Shuffle(ids);
        return Infos(tx, ids.Skip(page * SuggestionCount).Take(SuggestionCount), follows, followers).OrderBy(f => f.Profile.Level);
    }

    private void Seed(UserTransaction tx)
    {
        if (tx.FindLocal<StringValue>(SeedTable, "done") is not null)
        {
            return;
        }
        tx.PutLocal(SeedTable, new StringValue { Value = "done" }, "done");
        if (replay.Find("/client.api.Friend/List") is FriendListResponse friends)
        {
            var removed = replay.Exchanges("/client.api.Friend/UnFollow").SelectMany(e => ((FriendUnFollowRequest)e.Request).PublicUserIds).ToHashSet(StringComparer.Ordinal);
            var later = replay.Exchanges("/client.api.Friend/Follow").Select(e => ((FriendFollowRequest)e.Request).PublicUserId).Where(id => !removed.Contains(id));
            foreach (var id in friends.FriendList.Select(f => f.Profile.PublicUserId).Concat(later).Distinct(StringComparer.Ordinal))
            {
                Add(tx, FollowTable, id);
            }
            foreach (var id in friends.FollowerList.Select(f => f.Profile.PublicUserId).Distinct(StringComparer.Ordinal))
            {
                Add(tx, FollowerTable, id);
            }
        }
        if (replay.Find("/client.api.Meishi/ListFollow") is MeishiListFollowResponse cards)
        {
            foreach (var card in cards.Follows.Where(c => c.Meishi is { PublicUserId.Length: > 0 }))
            {
                tx.PutLocal(CardTable, card, card.Meishi.PublicUserId);
            }
        }
    }

    private static HashSet<string> Ids(UserTransaction tx, string table) => tx.AllLocal<StringValue>(table).Select(v => v.Value).ToHashSet(StringComparer.Ordinal);

    private static void Add(UserTransaction tx, string table, string publicUserId) => tx.PutLocal(table, new StringValue { Value = publicUserId }, publicUserId);

    private void Remove(UserTransaction tx, string table, IEnumerable<string> publicUserIds)
    {
        Seed(tx);
        foreach (var id in publicUserIds)
        {
            tx.DeleteLocal(table, id);
        }
    }
}
