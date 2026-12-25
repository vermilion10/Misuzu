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
    private const int Candidates = 30;
    private const double StrengthSpread = 0.08;
    private const int AverageRatePerPlay = 130;

    private static readonly double[] Strengths = [1.2, 1.0, 0.8];
    private const double LowerPlayers = 885;
    private const double LowerFinalPlayers = 2500;
    private const double UpperPlayers = 810;
    private const double UpperFinalPlayers = 1940;
    private const double KeepShare = 0.662;

    private static readonly (double Rate, double Rank)[] LowerTail = [(749, 197), (613, 243), (166, 626)];
    private static readonly (double Rate, double Rank)[] UpperTail = [(170, 580), (50, 740), (0, UpperPlayers)];
    private static readonly double[] FinalUpRanks = [1000, 1000, 1000, 1000, 775, 580, 490];
    private const double FinalTopKeepRank = 960;

    private readonly ContestTeams _teams;
    private readonly List<PvpRateRankingUser> _lower;
    private readonly List<PvpRateRankingUser> _upper;
    private readonly Lazy<List<Team>> _pool;
    private readonly Lazy<List<List<Member>>> _members;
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
        _members = new Lazy<List<List<Member>>>(() => Enumerable.Range(0, StageCount)
            .Select(stage => _pool.Value.SelectMany(t => t.Formations[stage].Slots).Where(ContestTeams.IsFilled).Select(s => new Member(s, _teams.Power(s, true))).ToList())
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
        var owners = pool.OrderBy(_ => random.Next()).Take(Strengths.Length).ToList();
        return Strengths.Select((strength, i) => Mix(owners[i], counts, perSlot * strength, random)).OrderByDescending(m => m.Power).Select((mix, i) =>
        {
            var type = PvpRateRivalType.High + i;
            var rival = new PvpRateRival { Profile = mix.Profile.Clone(), RivalType = type, EarnedRate = Earned(type, rate, random) };
            rival.Formations.AddRange(mix.Formations);
            return rival;
        }).ToList();
    }

    private Team Mix(Team owner, IReadOnlyList<int> counts, double power, Random random)
    {
        var bonus = owner.Formations[0].Slots.First(ContestTeams.IsFilled).SupportBonusPermyriad;
        var formations = new List<PvpRateUnitStageFormation>();
        var total = 0;
        for (var stage = 0; stage < StageCount; stage++)
        {
            var formation = new PvpRateUnitStageFormation { Stage = PvpRateStageType._1 + stage };
            var used = new HashSet<string>(StringComparer.Ordinal);
            while (formation.Slots.Count < counts[stage])
            {
                var target = power * (1 - StrengthSpread + random.NextDouble() * 2 * StrengthSpread);
                var near = _members.Value[stage].Where(m => !used.Contains(m.Slot.MainMemory.CharacterId)).OrderBy(m => Math.Abs(m.Power - target)).Take(Candidates).ToList();
                var member = near[random.Next(near.Count)];
                var slot = member.Slot.Clone();
                slot.SupportBonusPermyriad = bonus;
                used.Add(slot.MainMemory.CharacterId);
                formation.Slots.Add(slot);
                total += member.Power;
            }
            formations.Add(formation);
        }
        return new Team(owner.Profile, formations, total);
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
        (double Rate, double Rank) high = (users[^1].Rate, users.Count + 1);
        foreach (var low in Tail(grade, users.Count, Progress(users, number, now)))
        {
            if (value >= low.Rate && high.Rate > low.Rate)
            {
                return (int)Math.Round(low.Rank) - (int)Math.Floor((value - low.Rate) / (high.Rate - low.Rate) * (low.Rank - high.Rank));
            }
            high = low;
        }
        return (int)high.Rank;
    }

    public int UpRate(PvpRateGrade grade, int number, DateTimeOffset now)
    {
        return (int)grade >= FinalUpRanks.Length ? 0 : BorderRate(grade, FinalUpRanks[(int)grade] / FinalPlayers(grade), number, now);
    }

    public int KeepRate(PvpRateGrade grade, int number, DateTimeOffset now)
    {
        return grade switch
        {
            <= PvpRateGrade._3 => 0,
            >= PvpRateGrade._7 => BorderRate(grade, FinalTopKeepRank / UpperFinalPlayers, number, now),
            _ => BorderRate(grade, KeepShare, number, now),
        };
    }

    private int BorderRate(PvpRateGrade grade, double share, int number, DateTimeOffset now)
    {
        var users = Members(grade);
        if (users.Count == 0)
        {
            return 0;
        }
        var progress = Progress(users, number, now);
        if (grade > PvpRateGrade._3)
        {
            return (int)Math.Ceiling(BorderValue(users, grade, share, progress) * Scale(users, number, now));
        }
        var closing = DateTimeOffset.FromUnixTimeMilliseconds(ContestSeasons.End(number) - 1);
        var first = BorderValue(users, grade, share, 0) * Math.Min(1, Scale(users, number, now));
        var last = BorderValue(users, grade, share, 1) * Scale(users, number, closing);
        return (int)Math.Ceiling(first + (last - first) * progress);
    }

    private static double BorderValue(List<PvpRateRankingUser> users, PvpRateGrade grade, double share, double progress)
    {
        var rank = share * Players(grade, progress);
        (double Rate, double Rank) high = (users[^1].Rate, users.Count + 1);
        foreach (var low in Tail(grade, users.Count, progress))
        {
            if (rank <= low.Rank)
            {
                return low.Rate + (high.Rate - low.Rate) * Math.Clamp((low.Rank - rank) / (low.Rank - high.Rank), 0, 1);
            }
            high = low;
        }
        return 0;
    }

    private static IEnumerable<(double Rate, double Rank)> Tail(PvpRateGrade grade, int listed, double progress)
    {
        var players = Players(grade, progress);
        if (grade <= PvpRateGrade._3)
        {
            return LowerTail.Append((0, players));
        }
        var growth = (players - listed) / (UpperPlayers - listed);
        return UpperTail.Select(p => (p.Rate, listed + (p.Rank - listed) * growth));
    }

    private static double Players(PvpRateGrade grade, double progress)
    {
        var start = grade <= PvpRateGrade._3 ? LowerPlayers : UpperPlayers;
        return start + (FinalPlayers(grade) - start) * progress;
    }

    private static double Progress(List<PvpRateRankingUser> users, int number, DateTimeOffset now)
    {
        var recorded = RecordedPlays(users);
        var last = ContestSeasons.PlaysOffered(number, DateTimeOffset.FromUnixTimeMilliseconds(ContestSeasons.End(number)));
        return Math.Clamp((ContestSeasons.PlaysOffered(number, now) - recorded) / (double)Math.Max(1, last - recorded), 0, 1);
    }

    private static double FinalPlayers(PvpRateGrade grade) => grade <= PvpRateGrade._3 ? LowerFinalPlayers : UpperFinalPlayers;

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
        return ContestSeasons.PlaysOffered(number, now) / (double)RecordedPlays(users);
    }

    private static int RecordedPlays(List<PvpRateRankingUser> users)
    {
        var rate = users.Count > 0 ? users[0].Rate : 0;
        return Math.Max(1, (int)Math.Round(rate / (double)AverageRatePerPlay / ContestSeasons.DailyPlayCount)) * ContestSeasons.DailyPlayCount;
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
        profile.ProduceRecords.AddRange(EmptyRecords());
        return profile;
    }

    public IEnumerable<ProfileGetResponse.Types.ProduceRecord> EmptyRecords() => _records.Select(type => new ProfileGetResponse.Types.ProduceRecord { ProduceType = type });

    private sealed record Member(PvpRateUnitStageFormation.Types.Slot Slot, int Power);

    private sealed record Team(SimpleProfile Profile, IList<PvpRateUnitStageFormation> Formations, int Power);
}
