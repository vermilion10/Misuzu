using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Misuzu.Server.State;
using Slot = Campus.Common.Proto.Client.Api.PvpRateUnitStageFormation.Types.Slot;

namespace Misuzu.Server.Contests;

public sealed class ContestRivals
{
    private const string RankingPath = "/client.api.PvpRate/ListRanking";
    private const string GetPath = "/client.api.PvpRate/Get";
    private const string ProfilePath = "/client.api.Profile/Get";
    private const string StarterSupportCardId = "s_card-1-0010";
    private const int StageCount = 3;
    private const int CompleteSlotCount = 2;
    private const int Candidates = 8;
    private const int AverageRatePerPlay = 130;

    private static readonly double[] Strengths = [1.2, 1.0, 0.8];
    private static readonly (double Rate, int Rank)[] LowerTail = [(749, 197), (613, 243), (0, 794)];
    private static readonly (double Rate, int Rank)[] UpperTail = [(170, 580), (50, 740), (0, 810)];

    private readonly ContestTeams _teams;
    private readonly List<PvpRateRankingUser> _lower;
    private readonly List<PvpRateRankingUser> _upper;
    private readonly Lazy<List<Team>> _pool;
    private readonly List<ProduceType> _records;

    public ContestRivals(ReplayStore replay, ContestTeams teams)
    {
        _teams = teams;
        _records = (replay.Find(ProfilePath) as ProfileGetResponse)?.ProduceRecords.Select(r => r.ProduceType).ToList() ?? [];
        var rankings = replay.Every(RankingPath).OfType<PvpRateListRankingResponse>().Where(r => r.Users.Count > 0)
            .Select(r => r.Users.OrderBy(u => u.Rank).ToList()).OrderByDescending(u => u[0].Rate).ToList();
        _lower = rankings.FirstOrDefault() ?? [];
        _upper = rankings.LastOrDefault() ?? [];
        _pool = new Lazy<List<Team>>(() => rankings.SelectMany(r => r).Select(u => (u.Profile, u.Formations))
            .Concat(replay.Every(GetPath).OfType<PvpRateGetResponse>().SelectMany(r => r.Rivals).Select(r => (r.Profile, r.Formations)))
            .Where(t => t.Profile is { PublicUserId.Length: > 0, Meishi: not null } && IsComplete(t.Formations))
            .GroupBy(t => t.Profile.PublicUserId, StringComparer.Ordinal)
            .Select(g => new Team(g.Last().Profile, g.Last().Formations, _teams.Power(g.Last().Formations.Select(f => Trim(f, CompleteSlotCount)), true)))
            .ToList());
    }

    public int PoolSize => _pool.Value.Count;

    public List<PvpRateRival> Pick(string publicUserId, int power, int rate, PvpRateGrade grade, IReadOnlySet<string> previous, Random random)
    {
        var counts = _teams.SlotCounts(grade);
        var perSlot = power / (double)Math.Max(1, counts.Sum());
        var pool = _pool.Value.Where(t => t.Profile.PublicUserId != publicUserId).ToList();
        if (pool.Count < Strengths.Length)
        {
            throw GameErrorException.Invalid("no recorded contest teams to play against");
        }
        if (pool.Count(t => !previous.Contains(t.Profile.PublicUserId)) >= Strengths.Length)
        {
            pool.RemoveAll(t => previous.Contains(t.Profile.PublicUserId));
        }
        var picked = new List<Team>();
        foreach (var strength in Strengths)
        {
            var near = pool.Except(picked).OrderBy(t => Math.Abs(t.Power / (double)(StageCount * CompleteSlotCount) - perSlot * strength)).Take(Candidates).ToList();
            picked.Add(near[random.Next(near.Count)]);
        }
        return picked.OrderByDescending(t => t.Power).Select((team, i) =>
        {
            var type = PvpRateRivalType.High + i;
            var rival = new PvpRateRival { Profile = team.Profile.Clone(), RivalType = type, EarnedRate = Earned(type, rate, random) };
            rival.Formations.AddRange(team.Formations.Select((f, stage) => Fit(f, stage, counts[stage], random)));
            return rival;
        }).ToList();
    }

    public int Rank(int rate, PvpRateGrade grade, int number, DateTimeOffset now)
    {
        if (rate <= 0)
        {
            return 0;
        }
        var users = Members(grade);
        var scale = Scale(users, number, now);
        var above = users.Count(u => Scaled(u, scale) >= rate);
        if (above < users.Count || users.Count == 0)
        {
            return above + 1;
        }
        var value = rate / scale;
        (double Rate, int Rank) high = (users[^1].Rate, users.Count + 1);
        foreach (var low in grade <= PvpRateGrade._3 ? LowerTail : UpperTail)
        {
            if (value >= low.Rate && high.Rate > low.Rate)
            {
                return low.Rank - (int)Math.Floor((value - low.Rate) / (high.Rate - low.Rate) * (low.Rank - high.Rank));
            }
            high = low;
        }
        return high.Rank;
    }

    public List<PvpRateRankingUser> Ranking(PvpRateRankingUser self, PvpRateGrade grade, int number, DateTimeOffset now, int count)
    {
        var members = Members(grade);
        var scale = Scale(members, number, now);
        var users = members.Where(u => u.Profile?.PublicUserId != self.Profile.PublicUserId).Select(u =>
        {
            var user = u.Clone();
            user.Rate = Scaled(u, scale);
            return user;
        }).OrderByDescending(u => u.Rate).ToList();
        if (self.Rate > 0 && self.Rank <= users.Count)
        {
            users.Insert(self.Rank - 1, self);
        }
        return users.Take(count).Select((u, i) =>
        {
            var user = u.Clone();
            user.Rank = i + 1;
            return user;
        }).ToList();
    }

    private List<PvpRateRankingUser> Members(PvpRateGrade grade) => grade <= PvpRateGrade._3 ? _lower : _upper;

    private static double Scale(List<PvpRateRankingUser> users, int number, DateTimeOffset now)
    {
        if (users.Count == 0)
        {
            return 1;
        }
        var recorded = Math.Max(1, (int)Math.Round(users[0].Rate / (double)AverageRatePerPlay / ContestSeasons.DailyPlayCount)) * ContestSeasons.DailyPlayCount;
        return ContestSeasons.PlaysOffered(number, now) / (double)recorded;
    }

    private static int Scaled(PvpRateRankingUser user, double scale) => (int)Math.Round(user.Rate * scale);

    private static int Earned(PvpRateRivalType type, int rate, Random random)
    {
        var center = rate switch
        {
            <= 1000 => 138,
            < 6000 => 138 - (rate - 1000) * 70 / 5000,
            _ => 62,
        };
        return center + type switch
        {
            PvpRateRivalType.High => random.Next(2, 31),
            PvpRateRivalType.Middle => random.Next(-8, 2),
            _ => random.Next(-32, -8),
        };
    }

    private bool IsComplete(IList<PvpRateUnitStageFormation> formations)
    {
        return formations.Count == StageCount && formations.Select((f, i) => f.Stage == PvpRateStageType._1 + i
            && f.Slots.Count(ContestTeams.IsFilled) >= CompleteSlotCount
            && f.Slots.All(s => !s.IsDefault && (s.MainMemory is null || s.MainMemory.PlanType == ProducePlanType.Plan1 + i && _teams.IsKnown(s.MainMemory)) && (s.SubMemory is null || _teams.IsKnown(s.SubMemory)))).All(ok => ok);
    }

    private static PvpRateUnitStageFormation Trim(PvpRateUnitStageFormation formation, int count)
    {
        var result = new PvpRateUnitStageFormation { Stage = formation.Stage };
        result.Slots.AddRange(formation.Slots.Where(ContestTeams.IsFilled).Take(count).Select(s => s.Clone()));
        return result;
    }

    private PvpRateUnitStageFormation Fit(PvpRateUnitStageFormation formation, int stage, int count, Random random)
    {
        var result = Trim(formation, count);
        while (result.Slots.Count < count)
        {
            var used = result.Slots.Select(s => s.MainMemory.CharacterId).ToHashSet(StringComparer.Ordinal);
            var others = _pool.Value.SelectMany(t => t.Formations[stage].Slots).Where(s => ContestTeams.IsFilled(s) && !used.Contains(s.MainMemory.CharacterId)).ToList();
            var slot = others[random.Next(others.Count)].Clone();
            slot.SupportBonusPermyriad = result.Slots[0].SupportBonusPermyriad;
            result.Slots.Add(slot);
        }
        return result;
    }

    public ProfileGetResponse? Profile(string publicUserId)
    {
        if (_pool.Value.Find(t => t.Profile.PublicUserId == publicUserId) is not { } team)
        {
            return null;
        }
        var support = team.Profile.Meishi.MeishiBase?.SupportCardId ?? "";
        var profile = new ProfileGetResponse
        {
            Birthday = new ProfileBirthday(),
            FriendStatus = FriendStatusType.None,
            CompetitionGrade = CompetitionGrade._1,
            SupportCard = new SupportCard { Id = support.Length > 0 ? support : StarterSupportCardId, Level = 1 },
            PublicUserId = team.Profile.PublicUserId,
            ProducerLevel = team.Profile.Level,
            Name = team.Profile.Name,
            Comment = team.Profile.Comment,
            BadgeId = team.Profile.BadgeId,
            Meishi = team.Profile.Meishi.Clone(),
            Memory = team.Formations[0].Slots.First(ContestTeams.IsFilled).MainMemory.Clone(),
            MaxPvpRateUnitPower = team.Power,
            PvpRateGrade = _upper.Exists(u => u.Profile?.PublicUserId == publicUserId) ? PvpRateGrade._4 : PvpRateGrade._3,
        };
        profile.ProduceRecords.AddRange(_records.Select(type => new ProfileGetResponse.Types.ProduceRecord { ProduceType = type }));
        return profile;
    }

    private sealed record Team(SimpleProfile Profile, IList<PvpRateUnitStageFormation> Formations, int Power);
}
