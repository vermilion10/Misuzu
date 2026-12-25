using System.Collections;
using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Misuzu.Server.Contests;
using Misuzu.Server.Produce;
using Misuzu.Server.State;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Social;

public sealed class PlayerDirectory
{
    private const string ProfilePath = "/client.api.Profile/Get";
    private const string StarterSupportCardId = "s_card-1-0010";
    private const string StarterIdolCardId = "i_card-hski-1-000";

    private readonly ReplayStore _replay;
    private readonly MasterStore _master;
    private readonly ContestRivals _rivals;
    private readonly Lazy<Index> _index;

    public PlayerDirectory(ReplayStore replay, MasterStore master, ContestRivals rivals)
    {
        _replay = replay;
        _master = master;
        _rivals = rivals;
        _index = new Lazy<Index>(() => new Index(replay));
    }

    public IEnumerable<FriendInfo> Known => _index.Value.Friends.Values;

    public IEnumerable<SimpleProfile> Everyone => _index.Value.Profiles.Values;

    public int Count => _index.Value.Profiles.Count;

    public SimpleProfile? Find(string publicUserId)
    {
        if (_index.Value.Profiles.TryGetValue(publicUserId, out var profile))
        {
            return profile.Clone();
        }
        if (publicUserId == Rentals.PublicUserId)
        {
            var house = Rentals.Profile();
            house.Meishi = new Meishi { PublicUserId = publicUserId, MeishiBase = new MeishiBase() };
            return house;
        }
        return Recorded(publicUserId) is { } recorded
            ? new SimpleProfile { PublicUserId = recorded.PublicUserId, Name = recorded.Name, Level = recorded.ProducerLevel, Comment = recorded.Comment, BadgeId = recorded.BadgeId, Meishi = recorded.Meishi?.Clone() ?? new Meishi { PublicUserId = publicUserId, MeishiBase = new MeishiBase() } }
            : null;
    }

    public ProfileGetResponse? Profile(string publicUserId)
    {
        if (Recorded(publicUserId) is { } recorded)
        {
            var copy = recorded.Clone();
            copy.CommonResponse = null;
            return copy;
        }
        if (_rivals.Profile(publicUserId) is { } rival)
        {
            return rival;
        }
        if (Find(publicUserId) is not { } profile)
        {
            return null;
        }
        var friend = _index.Value.Friends.GetValueOrDefault(publicUserId);
        var response = new ProfileGetResponse
        {
            PublicUserId = profile.PublicUserId,
            Name = profile.Name,
            ProducerLevel = profile.Level,
            Comment = profile.Comment,
            BadgeId = profile.BadgeId,
            Birthday = new ProfileBirthday(),
            Meishi = profile.Meishi,
            PvpRateGrade = PvpRateGrade._1,
            CompetitionGrade = CompetitionGrade._1,
            Memory = friend?.Memory?.Clone() ?? StarterMemory(),
            SupportCard = friend?.SupportCard is { } card
                ? new SupportCard { Id = card.SupportCardId, Level = card.Level, LevelLimitRank = card.LevelLimitRank }
                : new SupportCard { Id = StarterSupportCardId, Level = 1 },
        };
        response.ProduceRecords.AddRange(_rivals.EmptyRecords());
        return response;
    }

    public FriendInfo? Friend(string publicUserId)
    {
        if (_index.Value.Friends.TryGetValue(publicUserId, out var known))
        {
            return known.Clone();
        }
        if (Find(publicUserId) is not { } simple || Profile(publicUserId) is not { } profile)
        {
            return null;
        }
        return new FriendInfo
        {
            Profile = simple,
            SupportCard = new FriendInfo.Types.SupportCard { SupportCardId = profile.SupportCard?.Id is { Length: > 0 } id ? id : StarterSupportCardId, Level = Math.Max(1, profile.SupportCard?.Level ?? 1), LevelLimitRank = profile.SupportCard?.LevelLimitRank ?? default },
            Memory = profile.Memory ?? StarterMemory(),
        };
    }

    private Memory StarterMemory()
    {
        var idol = _master.Get<Master.IdolCard>(StarterIdolCardId);
        var card = new ProduceCard { Id = idol.ProduceCardId };
        var memory = new Memory { Grade = ResultGrade.F, CharacterId = idol.CharacterId, IdolCardId = idol.Id, IdolCardSkinId = idol.OriginalIdolCardSkinId, PlanType = idol.PlanType, ProduceCard = card };
        memory.ExamBattleProduceCards.Add(card.Clone());
        return memory;
    }

    private ProfileGetResponse? Recorded(string publicUserId)
    {
        return _replay.FindExact(ProfilePath, new ProfileGetRequest { PublicUserId = publicUserId }) as ProfileGetResponse;
    }

    private sealed class Index
    {
        public Index(ReplayStore replay)
        {
            foreach (var response in replay.Responses())
            {
                Visit(response);
            }
            foreach (var card in replay.Every("/client.api.Meishi/ListFollow").OfType<MeishiListFollowResponse>().SelectMany(r => r.Follows).Where(f => f.Meishi is { PublicUserId.Length: > 0 }))
            {
                Profiles.TryAdd(card.Meishi.PublicUserId, new SimpleProfile { PublicUserId = card.Meishi.PublicUserId, Name = card.UserName, Level = 1, LastLoginTime = card.LastLoginTime, Meishi = card.Meishi });
            }
        }

        public Dictionary<string, SimpleProfile> Profiles { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, FriendInfo> Friends { get; } = new(StringComparer.Ordinal);

        private void Visit(IMessage message)
        {
            switch (message)
            {
                case SimpleProfile { PublicUserId.Length: > 0, Meishi: not null } profile:
                    Profiles[profile.PublicUserId] = profile;
                    return;
                case FriendInfo { Profile: { PublicUserId.Length: > 0, Meishi: not null }, SupportCard: not null, Memory: not null } friend:
                    Friends[friend.Profile.PublicUserId] = friend;
                    break;
            }
            foreach (var field in message.Descriptor.Fields.InFieldNumberOrder())
            {
                if (field.IsMap || field.FieldType != FieldType.Message || !Leads(field.MessageType))
                {
                    continue;
                }
                switch (field.Accessor.GetValue(message))
                {
                    case IList list:
                        foreach (IMessage child in list)
                        {
                            Visit(child);
                        }
                        break;
                    case IMessage child:
                        Visit(child);
                        break;
                }
            }
        }

        private readonly Dictionary<MessageDescriptor, bool> _leads = [];

        private bool Leads(MessageDescriptor type)
        {
            if (type == SimpleProfile.Descriptor)
            {
                return true;
            }
            if (_leads.TryGetValue(type, out var known))
            {
                return known;
            }
            _leads[type] = false;
            return _leads[type] = type.Fields.InFieldNumberOrder().Any(f => !f.IsMap && f.FieldType == FieldType.Message && Leads(f.MessageType));
        }
    }
}
