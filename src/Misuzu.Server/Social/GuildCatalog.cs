using System.Globalization;
using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Misuzu.Server.State;
using HomeInfo = Campus.Common.Proto.Client.Api.GuildTopResponse.Types.HomeInfo;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Social;

public sealed class GuildCatalog
{
    private const int CircleCount = 80;
    private const int BucketCount = 100;
    private const int SmallestCircle = 5;
    private const string IdLetters = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";

    private readonly MasterStore _master;
    private readonly ReplayStore _replay;
    private readonly PlayerDirectory _players;
    private readonly Lazy<Content> _content;

    public GuildCatalog(MasterStore master, ReplayStore replay, PlayerDirectory players)
    {
        _master = master;
        _replay = replay;
        _players = players;
        _content = new Lazy<Content>(Build);
    }

    public HomeInfo? Recorded => _content.Value.Recorded?.Clone();

    public IEnumerable<HomeInfo> Circles => _content.Value.Circles.Values.Select(c => c.Clone());

    public IReadOnlyList<string> FreePlayers => _content.Value.Free;

    public HomeInfo? Find(string publicGuildId) => _content.Value.Circles.GetValueOrDefault(publicGuildId)?.Clone();

    public string? CircleOf(string publicUserId) => _content.Value.Members.GetValueOrDefault(publicUserId);

    public static ulong Hash(params object[] parts)
    {
        var hash = 14695981039346656037UL;
        foreach (var c in string.Join('|', parts))
        {
            hash = (hash ^ c) * 1099511628211UL;
        }
        hash = (hash ^ (hash >> 33)) * 0xff51afd7ed558ccdUL;
        hash = (hash ^ (hash >> 33)) * 0xc4ceb9fe1a85ec53UL;
        return hash ^ (hash >> 33);
    }

    public static string Cut(string text, int length)
    {
        var info = new StringInfo(text);
        return info.LengthInTextElements <= length ? text : info.SubstringByTextElements(0, length);
    }

    private Content Build()
    {
        var setting = _master.All<Master.Setting>().First();
        var recorded = _replay.Every("/client.api.Guild/Top").OfType<GuildTopResponse>().LastOrDefault(r => r.HomeInfo is not null)?.HomeInfo.Clone();
        var self = (_replay.Find("/client.api.User/Get") as UserGetResponse)?.UserData?.User?.PublicUserId ?? "";
        var profiles = _replay.Every("/client.api.Profile/Get").OfType<ProfileGetResponse>()
            .Where(p => p.PublicUserId.Length > 0 && p.PublicUserId != self)
            .GroupBy(p => p.PublicUserId, StringComparer.Ordinal).Select(g => g.Last()).ToList();
        var circles = new Dictionary<string, HomeInfo>(StringComparer.Ordinal);
        var used = profiles.Select(p => p.PublicUserId).Append(self).ToHashSet(StringComparer.Ordinal);
        if (recorded is { PublicGuildId.Length: > 0 })
        {
            recorded.DonationRequestList.Clear();
            recorded.JoinRequestList.Clear();
            recorded.ReceivedDonationInfo = null;
            used.UnionWith(recorded.MemberList.Select(m => m.Profile.PublicUserId));
            var others = recorded.MemberList.Where(m => m.Profile.PublicUserId != self).Select(m => Member(m.Profile.PublicUserId, m.RoleType)).ToList();
            var all = recorded.MemberList.Select(m => Member(m.Profile.PublicUserId, m.RoleType)).ToList();
            recorded.MemberList.Clear();
            recorded.MemberList.AddRange(all);
            if (others.Any(m => m.RoleType == GuildRoleType.Leader))
            {
                var open = recorded.Clone();
                open.MemberList.Clear();
                open.MemberList.AddRange(others);
                foreach (var reaction in open.LeaderMessageReactionList.ToList())
                {
                    reaction.IsReacted = false;
                    reaction.PublicUserIds.Remove(self);
                    if (reaction.PublicUserIds.Count == 0)
                    {
                        open.LeaderMessageReactionList.Remove(reaction);
                    }
                }
                circles[open.PublicGuildId] = open;
            }
        }
        else
        {
            recorded = null;
        }

        var buckets = _players.Everyone.Where(p => p.PublicUserId.Length > 0 && p.Name.Length > 0 && p.LastLoginTime > 0 && !used.Contains(p.PublicUserId))
            .Select(p => (Id: p.PublicUserId, Hash: Hash("pool", p.PublicUserId))).OrderBy(p => p.Hash)
            .ToLookup(p => (int)(p.Hash / 1000 % BucketCount), p => p.Id);
        var placed = new HashSet<string>(StringComparer.Ordinal);
        var achievements = _master.All<Master.AchievementProgress>().GroupBy(a => a.AchievementId, StringComparer.Ordinal)
            .Where(g => g.Key.StartsWith("achieve-o_", StringComparison.Ordinal) || g.Key.StartsWith("achieve-p_common", StringComparison.Ordinal))
            .Select(g => new Achievement { AchievementId = g.Key, Threshold = g.Min(a => a.Threshold) })
            .OrderBy(a => a.AchievementId, StringComparer.Ordinal).ToList();
        var named = profiles.Where(p => p.JoinedGuildName.Length > 0 && p.JoinedGuildName != recorded?.Name).GroupBy(p => p.JoinedGuildName, StringComparer.Ordinal)
            .Select(g => (Name: g.Key, Key: "named " + g.Key, Bucket: CircleCount + (int)(Hash("named", g.Key) % (BucketCount - CircleCount)), Members: g.Select(p => p.PublicUserId).ToList()));
        foreach (var (name, key, bucket, members) in named.Concat(Enumerable.Range(0, CircleCount).Select(i => (Name: "", Key: "slot " + i, Bucket: i, Members: new List<string>()))))
        {
            var seed = Hash("circle", key);
            var size = SmallestCircle + (int)(seed % (ulong)(setting.GuildMemberLimitCount - SmallestCircle));
            var ids = members.Concat(buckets[bucket].Where(id => !placed.Contains(id))).Take(size).ToList();
            var leader = ids.Count > 0 ? _players.Find(ids[0]) : null;
            if (leader is null)
            {
                continue;
            }
            placed.UnionWith(ids);
            var automatic = seed / 100 % 3 != 0;
            var circle = new HomeInfo
            {
                PublicGuildId = Id(seed),
                Name = Cut(name.Length > 0 ? name : $"{Cut(leader.Name, setting.GuildNameLengthLimit - 5)}のサークル", setting.GuildNameLengthLimit),
                Achievement = achievements.Count > 0 ? achievements[(int)(seed / 1000 % (ulong)achievements.Count)].Clone() : new Achievement { AchievementId = setting.InitialAchievementID, Threshold = 1 },
                IsAutoApproveJoinRequest = automatic,
                ActivityPolicyType = (GuildActivityPolicyType)(1 + (int)(seed / 7 % 6)),
                Description = automatic ? "どなたでも歓迎です！" : "申請お待ちしています！",
                LeaderMessage = Cut(leader.Comment.Length > 0 ? leader.Comment : "よろしくお願いします！", setting.GuildLeaderMessageLengthLimit),
                LeaderMessageEditedTime = leader.LastLoginTime,
            };
            circle.MemberList.AddRange(ids.Select((id, i) => Member(id, i == 0 ? GuildRoleType.Leader : GuildRoleType.Member)));
            circles.TryAdd(circle.PublicGuildId, circle);
        }
        var index = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var circle in circles.Values)
        {
            foreach (var member in circle.MemberList)
            {
                index.TryAdd(member.Profile.PublicUserId, circle.PublicGuildId);
            }
        }
        return new Content(recorded, circles, index, buckets.SelectMany(b => b).Where(id => !placed.Contains(id)).ToList());
    }

    public static GuildMemberInfo Member(string publicUserId, GuildRoleType role) => new() { Profile = new SimpleProfile { PublicUserId = publicUserId }, RoleType = role };

    public static string Id(ulong seed)
    {
        var letters = new char[9];
        for (var i = 0; i < letters.Length; i++)
        {
            letters[i] = IdLetters[(int)(seed % (ulong)IdLetters.Length)];
            seed /= (ulong)IdLetters.Length;
        }
        return new string(letters);
    }

    private sealed record Content(HomeInfo? Recorded, Dictionary<string, HomeInfo> Circles, Dictionary<string, string> Members, List<string> Free);
}
