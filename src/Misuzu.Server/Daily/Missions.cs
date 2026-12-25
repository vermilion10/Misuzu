using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Google.Protobuf.WellKnownTypes;
using Misuzu.Server.State;
using Common = Campus.Common.Proto.Client.Common;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Daily;

public sealed class Missions(MasterStore master, Social.Friends friends, ILogger logger)
{
    private const string ResetTable = "MissionReset";

    private static readonly HashSet<MissionCategory> Tracked = [MissionCategory.Daily, MissionCategory.Weekly, MissionCategory.Normal, MissionCategory.Achievement, MissionCategory.MainTask];

    private readonly Lazy<Index> _index = new(() => new Index(master));

    private Index Data => _index.Value;

    public event Action<UserTransaction>? Counting;

    public void Apply(UserTransaction tx)
    {
        if (tx.MissionEvents.Count == 0 && !tx.MissionRefresh)
        {
            return;
        }
        Counting?.Invoke(tx);
        Reset(tx);
        HashSet<string>? active = null;
        foreach (var e in tx.MissionEvents)
        {
            foreach (var mission in Data.ByType.GetValueOrDefault(e.Type, []).Where(m => Matches(m, e)))
            {
                if (mission.Category == MissionCategory.MainTask && !(active ??= ActiveMainTasks(tx)).Contains(mission.Id))
                {
                    continue;
                }
                var row = Row(tx, mission);
                Advance(tx, mission, row, row.Progress + e.Amount);
            }
        }
        tx.MissionEvents.Clear();
        if (tx.MissionRefresh)
        {
            RefreshAbsolute(tx);
            tx.MissionRefresh = false;
        }
    }

    public void Reset(UserTransaction tx)
    {
        var today = Counters.Day(tx.Now);
        var week = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        ResetIf(tx, "daily", MissionCategory.Daily, ResetTimingType.Daily, day => day == today);
        ResetIf(tx, "weekly", MissionCategory.Weekly, ResetTimingType.Weekly, day => day.AddDays(-(((int)day.DayOfWeek + 6) % 7)) == week);
    }

    public MissionReceiveResponse Receive(UserTransaction tx, MissionReceiveRequest request)
    {
        Reset(tx);
        var response = new MissionReceiveResponse();
        var results = new Results();
        var points = new Results();
        var achievements = new Dictionary<string, MissionReceiveResponse.Types.MasterAchievementProgressResult>(StringComparer.Ordinal);
        foreach (var claim in request.Missions)
        {
            ReceiveThreshold(tx, claim.MissionId, claim.Threshold, results, achievements);
        }
        foreach (var claim in request.MissionPoints)
        {
            var row = tx.Find<UserMissionPoint>(claim.MissionPointId) ?? throw GameErrorException.NotFound($"mission point {claim.MissionPointId}");
            foreach (var point in claim.Points)
            {
                var set = Data.PointRewards.GetValueOrDefault((claim.MissionPointId, point))
                    ?? throw GameErrorException.NotFound($"mission point reward {claim.MissionPointId} {point}");
                if (row.Point < point || row.ReceivedPoints.Contains(point))
                {
                    throw GameErrorException.Invalid($"mission point reward {claim.MissionPointId} {point} is not receivable");
                }
                row.ReceivedPoints.Add(point);
                foreach (var reward in set.Rewards)
                {
                    points.Add(Grant(tx, reward));
                }
            }
            tx.Put(row);
        }
        response.Results.AddRange(results.All);
        response.MissionPointResults.AddRange(points.All);
        response.MasterAchievementProgressResults.AddRange(achievements.Values);
        response.MainTaskResults.AddRange(request.Missions.Where(m => Data.MainTasks.ContainsKey(m.MissionId)).Select(m => new Campus.Common.Proto.Client.Api.Common.Mission { MissionId = m.MissionId, Threshold = m.Threshold }));
        tx.MissionRefresh = true;
        return response;
    }

    public MissionReceiveGroupResponse ReceiveGroup(UserTransaction tx, string missionGroupId)
    {
        Reset(tx);
        var response = new MissionReceiveGroupResponse();
        response.Results.AddRange(GroupReward(tx, missionGroupId));
        return response;
    }

    public MissionReceiveGroupAllResponse ReceiveGroupAll(UserTransaction tx, string missionGroupId)
    {
        Reset(tx);
        var group = master.All<Master.MissionGroup>().FirstOrDefault(g => g.Id == missionGroupId) ?? throw GameErrorException.NotFound($"mission group {missionGroupId}");
        var results = new Results();
        var achievements = new Dictionary<string, MissionReceiveResponse.Types.MasterAchievementProgressResult>(StringComparer.Ordinal);
        foreach (var missionId in group.MissionIds)
        {
            var row = tx.Find<UserMission>(missionId);
            if (row is null)
            {
                continue;
            }
            foreach (var step in Data.Steps.GetValueOrDefault(missionId, []).Where(s => s.Threshold <= row.Progress && !row.ReceivedThresholds.Contains(s.Threshold)))
            {
                ReceiveThreshold(tx, missionId, (int)step.Threshold, results, achievements);
            }
        }
        var response = new MissionReceiveGroupAllResponse();
        response.Results.AddRange(results.All);
        response.GroupResults.AddRange(GroupReward(tx, missionGroupId, quiet: true));
        tx.MissionRefresh = true;
        return response;
    }

    public void ReceivePass(UserTransaction tx, MissionReceivePassRequest request)
    {
        var pass = master.All<Master.MissionPass>().FirstOrDefault(p => p.Id == request.MissionPassId) ?? throw GameErrorException.NotFound($"mission pass {request.MissionPassId}");
        var points = tx.Find<UserMissionPassPoint>(pass.Id, pass.MissionPassPointId)?.Point ?? 0;
        var row = tx.Find<UserMissionPass>(pass.Id) ?? new UserMissionPass { MissionPassId = pass.Id };
        var steps = master.All<Master.MissionPassProgress>().Where(p => p.MissionPassId == pass.Id).ToDictionary(p => p.Threshold);
        var repeat = steps.Values.FirstOrDefault(p => p.Repeat && p.RepeatPoint > 0);
        foreach (var threshold in request.NormalThresholds)
        {
            var step = Step(threshold);
            if (points < threshold || row.ReceivedNormalThresholds.Contains(threshold))
            {
                throw GameErrorException.Invalid($"mission pass {pass.Id} step {threshold} is not receivable");
            }
            row.ReceivedNormalThresholds.Add(threshold);
            Grant(tx, step.NormalReward);
        }
        foreach (var threshold in request.PremiumThresholds)
        {
            var step = Step(threshold);
            if (!row.HasPremiumPass || points < threshold || row.ReceivedPremiumThresholds.Contains(threshold))
            {
                throw GameErrorException.Invalid($"mission pass {pass.Id} premium step {threshold} is not receivable");
            }
            row.ReceivedPremiumThresholds.Add(threshold);
            if (step.PremiumReward is { ResourceType: not ResourceType.Unknown })
            {
                Grant(tx, step.PremiumReward);
            }
        }
        tx.Put(row);

        Master.MissionPassProgress Step(int threshold)
        {
            if (steps.TryGetValue(threshold, out var step))
            {
                return step;
            }
            return repeat is not null && threshold > repeat.Threshold && (threshold - repeat.Threshold) % repeat.RepeatPoint == 0
                ? repeat
                : throw GameErrorException.NotFound($"mission pass {pass.Id} step {threshold}");
        }
    }

    public void ExchangePassPoint(UserTransaction tx, string missionPassId, int threshold)
    {
        var now = tx.Now.ToUnixTimeMilliseconds();
        var pass = master.All<Master.MissionPass>().FirstOrDefault(p => p.Id == missionPassId) ?? throw GameErrorException.NotFound($"mission pass {missionPassId}");
        if (now < pass.StartTime || now > pass.EndTime)
        {
            throw GameErrorException.Invalid($"mission pass {pass.Id} is not open");
        }
        if (!master.All<Master.MissionPassProgress>().Any(p => p.MissionPassId == pass.Id && p.Threshold == threshold && !p.Repeat))
        {
            throw GameErrorException.NotFound($"mission pass {pass.Id} step {threshold}");
        }
        var row = tx.Find<UserMissionPassPoint>(pass.Id, pass.MissionPassPointId) ?? new UserMissionPassPoint { MissionPassId = pass.Id, MissionPassPointId = pass.MissionPassPointId };
        if (threshold <= row.Point)
        {
            throw GameErrorException.Invalid($"mission pass {pass.Id} already has {row.Point} points");
        }
        Inventory.ConsumeJewels(tx, (long)(threshold - row.Point) * master.All<Master.Setting>().First().MissionPassPointExchangeJewel);
        row.Point = threshold;
        tx.Put(row);
    }

    private void ReceiveThreshold(UserTransaction tx, string missionId, int threshold, Results results, Dictionary<string, MissionReceiveResponse.Types.MasterAchievementProgressResult> achievements)
    {
        var mission = Data.Missions.GetValueOrDefault(missionId) ?? throw GameErrorException.NotFound($"mission {missionId}");
        var step = Data.Steps.GetValueOrDefault(missionId, []).FirstOrDefault(s => s.Threshold == threshold)
            ?? throw GameErrorException.NotFound($"mission {missionId} threshold {threshold}");
        var row = tx.Find<UserMission>(missionId);
        if (row is null || row.Progress < threshold || row.ReceivedThresholds.Contains(threshold))
        {
            throw GameErrorException.Invalid($"mission {missionId} threshold {threshold} is not receivable");
        }
        var before = row.ReceivedThresholds.DefaultIfEmpty(0).Max();
        row.ReceivedThresholds.Add(threshold);
        tx.Put(row);
        foreach (var reward in step.Rewards)
        {
            results.Add(Grant(tx, reward));
        }
        if (step.MissionPoint > 0 && Data.GroupPoint.GetValueOrDefault(missionId) is { } pointId)
        {
            var point = tx.Find<UserMissionPoint>(pointId) ?? new UserMissionPoint { MissionPointId = pointId };
            point.Point += step.MissionPoint;
            tx.Put(point);
        }
        if (mission.Category == MissionCategory.Achievement && Data.Achievements.GetValueOrDefault(missionId)?.CharacterId is { Length: > 0 } characterId
            && Data.MasterAchievement.GetValueOrDefault(characterId) is { } masterId && masterId != missionId)
        {
            var masterRow = Row(tx, Data.Missions[masterId]);
            if (!achievements.TryGetValue(masterId, out var result))
            {
                result = new MissionReceiveResponse.Types.MasterAchievementProgressResult { MasterAchievementId = masterId, BeforeProgress = (int)masterRow.Progress };
                achievements[masterId] = result;
            }
            Advance(tx, Data.Missions[masterId], masterRow, masterRow.Progress + 1);
            result.AfterProgress = (int)masterRow.Progress;
            result.MasterAchievementProgresses.Add(new MissionReceiveResponse.Types.MasterAchievementProgress
            {
                AchievementId = missionId, BeforeThreshold = (int)before, AfterThreshold = threshold, Progress = (int)row.Progress,
            });
        }
    }

    private IEnumerable<Common.RewardResult> GroupReward(UserTransaction tx, string missionGroupId, bool quiet = false)
    {
        var group = master.All<Master.MissionGroup>().FirstOrDefault(g => g.Id == missionGroupId) ?? throw GameErrorException.NotFound($"mission group {missionGroupId}");
        var row = tx.Find<UserMissionGroup>(group.Id) ?? new UserMissionGroup { MissionGroupId = group.Id };
        var complete = group.MissionIds.All(id => tx.Find<UserMission>(id) is { } m && Data.Steps.GetValueOrDefault(id, []).All(s => m.ReceivedThresholds.Contains(s.Threshold)));
        if (group.Rewards.Count == 0 || row.Received || !complete)
        {
            return quiet ? [] : throw GameErrorException.Invalid($"mission group {group.Id} reward is not receivable");
        }
        row.Received = true;
        tx.Put(row);
        return group.Rewards.Select(r => Grant(tx, r)).ToList();
    }

    public Common.RewardResult GrantReward(UserTransaction tx, Common.Reward reward) => Grant(tx, reward);

    private Common.RewardResult Grant(UserTransaction tx, Common.Reward reward)
    {
        switch (reward.ResourceType)
        {
            case ResourceType.Item or ResourceType.JewelTotal or ResourceType.ProduceCardSkin:
                return Grants.Resource(tx, reward.ResourceType, reward.ResourceId, reward.Quantity);
            case ResourceType.UserExp:
                return Progression.AddExp(tx, master, reward.Quantity);
            case ResourceType.DearnessPoint:
            {
                var character = tx.Find<UserCharacter>(reward.ResourceId) ?? new UserCharacter { CharacterId = reward.ResourceId };
                var before = character.DearnessPoint;
                character.DearnessPoint += reward.Quantity;
                tx.Put(character);
                return new Common.RewardResult { ResourceType = reward.ResourceType, ResourceId = reward.ResourceId, Quantity = reward.Quantity, BeforeQuantity = before, AfterQuantity = character.DearnessPoint };
            }
            case ResourceType.MissionPassPoint:
                return AddPassPoint(tx, reward.ResourceId, reward.Quantity);
            case ResourceType.FriendFollowLimitCount:
            {
                var profile = tx.Single<UserProfile>();
                var before = profile.AdditionFollowLimitCount;
                profile.AdditionFollowLimitCount += reward.Quantity;
                tx.Put(profile);
                return new Common.RewardResult { ResourceType = reward.ResourceType, Quantity = reward.Quantity, BeforeQuantity = before, AfterQuantity = profile.AdditionFollowLimitCount };
            }
            case ResourceType.Costume:
                Cards.Collection.GrantCostume(tx, reward.ResourceId, "");
                return new Common.RewardResult { ResourceType = reward.ResourceType, ResourceId = reward.ResourceId, Quantity = reward.Quantity, AfterQuantity = 1 };
            case ResourceType.CostumeHead:
                Cards.Collection.GrantCostume(tx, "", reward.ResourceId);
                return new Common.RewardResult { ResourceType = reward.ResourceType, ResourceId = reward.ResourceId, Quantity = reward.Quantity, AfterQuantity = 1 };
            default:
                logger.LogWarning("Mission reward {Type} {Id} x{Quantity} is not granted", reward.ResourceType, reward.ResourceId, reward.Quantity);
                return new Common.RewardResult { ResourceType = reward.ResourceType, ResourceId = reward.ResourceId, Quantity = reward.Quantity };
        }
    }

    private Common.RewardResult AddPassPoint(UserTransaction tx, string passPointId, int quantity)
    {
        var now = tx.Now.ToUnixTimeMilliseconds();
        var pass = master.All<Master.MissionPass>().Where(p => p.MissionPassPointId == passPointId && p.StartTime <= now && now <= p.EndTime).MaxBy(p => p.StartTime);
        var result = new Common.RewardResult { ResourceType = ResourceType.MissionPassPoint, ResourceId = passPointId, Quantity = quantity };
        if (pass is null)
        {
            return result;
        }
        var row = tx.Find<UserMissionPassPoint>(pass.Id, passPointId) ?? new UserMissionPassPoint { MissionPassId = pass.Id, MissionPassPointId = passPointId };
        result.BeforeQuantity = row.Point;
        row.Point += quantity;
        result.AfterQuantity = row.Point;
        tx.Put(row);
        return result;
    }

    private void ResetIf(UserTransaction tx, string key, MissionCategory category, ResetTimingType timing, Func<DateTime, bool> current)
    {
        var stamp = tx.FindLocal<Int64Value>(ResetTable, key)?.Value;
        if (stamp is null)
        {
            var times = tx.All<UserMission>()
                .Where(m => Data.Missions.GetValueOrDefault(m.MissionId)?.Category == category && (m.Progress > 0 || m.ReceivedThresholds.Count > 0))
                .Select(m => m.FirstThresholdClearTime).Where(t => t > 0).ToList();
            stamp = times.Count > 0 ? times.Max() : tx.Now.ToUnixTimeMilliseconds();
        }
        if (!current(Counters.Day(stamp.Value)))
        {
            foreach (var row in tx.All<UserMission>().Where(m => Data.Missions.GetValueOrDefault(m.MissionId)?.Category == category && (m.Progress > 0 || m.ReceivedThresholds.Count > 0)).ToList())
            {
                row.Progress = 0;
                row.ReceivedThresholds.Clear();
                tx.Put(row);
            }
            foreach (var row in tx.All<UserMissionPoint>().Where(p => Data.PointReset.GetValueOrDefault(p.MissionPointId) == timing && (p.Point > 0 || p.ReceivedPoints.Count > 0)).ToList())
            {
                row.Point = 0;
                row.ReceivedPoints.Clear();
                tx.Put(row);
            }
            stamp = tx.Now.ToUnixTimeMilliseconds();
        }
        if (tx.FindLocal<Int64Value>(ResetTable, key)?.Value != stamp)
        {
            tx.PutLocal(ResetTable, new Int64Value { Value = stamp.Value }, key);
        }
    }

    public HashSet<string> ActiveMainTasks(UserTransaction tx)
    {
        var received = tx.All<UserMission>().Where(m => m.ReceivedThresholds.Count > 0 && Data.MainTasks.ContainsKey(m.MissionId)).Select(m => m.MissionId).ToHashSet(StringComparer.Ordinal);
        return Data.MainTasks.Values.GroupBy(t => t.MainTaskGroupId)
            .Select(g => g.OrderBy(t => t.Number).FirstOrDefault(t => !received.Contains(t.MissionId)))
            .Where(t => t is not null).Select(t => t!.MissionId).ToHashSet(StringComparer.Ordinal);
    }

    public IReadOnlyDictionary<string, Master.MainTask> MainTasks => Data.MainTasks;

    public IEnumerable<Common.RewardResult> ClearMainTask(UserTransaction tx, string missionId)
    {
        var task = Data.MainTasks.GetValueOrDefault(missionId) ?? throw new ArgumentException($"main task {missionId} does not exist");
        var row = Row(tx, Data.Missions[missionId]);
        if (row.ReceivedThresholds.Contains(task.Threshold))
        {
            return [];
        }
        Advance(tx, Data.Missions[missionId], row, Math.Max(row.Progress, task.Threshold));
        row.ReceivedThresholds.Add(task.Threshold);
        tx.Put(row);
        tx.MissionRefresh = true;
        return task.Rewards.Concat(task.AdditionalRewards).Select(r => Grant(tx, r)).ToList();
    }

    public void CompleteMainTask(UserTransaction tx, string missionId)
    {
        var task = Data.MainTasks.GetValueOrDefault(missionId) ?? throw new ArgumentException($"main task {missionId} does not exist");
        var row = Row(tx, Data.Missions[missionId]);
        if (row.Progress < task.Threshold)
        {
            Advance(tx, Data.Missions[missionId], row, task.Threshold);
        }
    }

    private void RefreshAbsolute(UserTransaction tx)
    {
        var idolCards = tx.All<UserIdolCard>().ToList();
        var supportCards = tx.All<UserSupportCard>().ToList();
        var characters = tx.All<UserCharacter>().ToDictionary(c => c.CharacterId, StringComparer.Ordinal);
        var dearness = tx.All<UserDearnessStory>().Where(Progression.IsReached).GroupBy(s => s.CharacterId).ToDictionary(g => g.Key, g => (long)g.Max(s => s.DearnessLevel), StringComparer.Ordinal);
        var cardCharacter = master.All<Master.IdolCard>().ToDictionary(c => c.Id, c => c.CharacterId, StringComparer.Ordinal);
        var costumeCharacter = master.All<Master.Costume>().ToDictionary(c => c.Id, c => c.CharacterId, StringComparer.Ordinal);
        var costumes = tx.All<UserCostume>().GroupBy(c => costumeCharacter.GetValueOrDefault(c.CostumeId, "")).ToDictionary(g => g.Key, g => (long)g.Count(), StringComparer.Ordinal);
        var cardsByCharacter = idolCards.GroupBy(c => cardCharacter.GetValueOrDefault(c.IdolCardId, "")).ToDictionary(g => g.Key, g => (long)g.Count(), StringComparer.Ordinal);
        var limitRanks = idolCards.ToDictionary(c => c.IdolCardId, c => (long)c.LevelLimitRank, StringComparer.Ordinal);
        var stars = tx.All<UserMission>()
            .Where(m => Data.Achievements.GetValueOrDefault(m.MissionId) is { CharacterId.Length: > 0 } a && Data.Missions[m.MissionId].Type != MissionType.AbsoluteCharacterIdolAchievementCount)
            .GroupBy(m => Data.Achievements[m.MissionId].CharacterId)
            .ToDictionary(g => g.Key, g => (long)g.Sum(m => m.ReceivedThresholds.Count), StringComparer.Ordinal);
        var profile = tx.Single<UserProfile>();
        var activeTasks = ActiveMainTasks(tx);
        var producerLevel = Progression.Level(master, profile.Exp);
        var towerStars = tx.All<UserTower>().Sum(t => (long)t.TotalClearRank);
        var groupTypes = master.All<Master.ProduceGroup>().ToDictionary(g => g.Id, g => g.Type, StringComparer.Ordinal);
        var trueEnds = characters.Values.ToDictionary(c => c.CharacterId, c => c.TrueEndProduceTypes.ToHashSet(), StringComparer.Ordinal);
        var achievementCount = tx.All<UserMission>()
            .Where(m => Data.Missions.GetValueOrDefault(m.MissionId)?.Category == MissionCategory.Achievement)
            .Sum(m => (long)m.ReceivedThresholds.Count);

        foreach (var mission in Data.Absolute)
        {
            if (mission.Category == MissionCategory.MainTask && !activeTasks.Contains(mission.Id))
            {
                continue;
            }
            var character = mission.TargetIds1.FirstOrDefault();
            long? value = mission.Type switch
            {
                MissionType.AbsoluteIdolCardLevelLimitRank => mission.TargetIds2.Count > 0 ? limitRanks.GetValueOrDefault(mission.TargetIds2[0]) : null,
                MissionType.AbsoluteIdolCardCount => character is null ? idolCards.Count : cardsByCharacter.GetValueOrDefault(character),
                MissionType.AbsoluteSupportCardCount => supportCards.Count,
                MissionType.AbsoluteSupportCardLevel => supportCards.Select(c => (long)c.Level).DefaultIfEmpty(0).Max(),
                MissionType.AbsoluteIdolCardPotentialRankCount => idolCards.Count(c => (int)c.PotentialRank >= mission.TargetValue),
                MissionType.AbsoluteFanCount => character is null ? profile.TotalFanCount : characters.GetValueOrDefault(character)?.FanCount ?? 0,
                MissionType.AbsoluteDearnessLevel => character is null ? dearness.Values.DefaultIfEmpty(0).Max() : dearness.GetValueOrDefault(character),
                MissionType.AbsoluteCharacterCostumeCount => character is null ? null : costumes.GetValueOrDefault(character),
                MissionType.AbsoluteCharacterIdolAchievementCount => character is null ? null : stars.GetValueOrDefault(character),
                MissionType.AbsoluteProducerLevel => producerLevel,
                MissionType.AbsoluteTowerTotalClearRank => towerStars,
                MissionType.AbsoluteTowerCharacterTotalClearRank when mission.TargetIds1.Count > 0 => Road.IdolRoad.CharacterStars(tx, mission.TargetIds1[0]),
                MissionType.AbsoluteAchievementCount => achievementCount,
                MissionType.AbsoluteIdolCardPrimaStellaCount => idolCards.Count(c => c.PrimaStellaUpgradedTime > 0),
                MissionType.AbsoluteFollowCount => friends.FollowCount(tx),
                MissionType.AbsoluteFollowerCount => friends.FollowerCount(tx),
                MissionType.AbsoluteMeishiExchangeCount => tx.Find<UserCount>(CountType.MeishiFollow)?.TotalCount ?? 0,
                MissionType.AbsoluteIdolCardLevelLimitRankCount => idolCards.Count(c => (int)c.LevelLimitRank >= mission.TargetValue),
                MissionType.AbsoluteSupportCardLevelCount => supportCards.Count(c => c.Level >= mission.TargetValue),
                MissionType.AbsolutePvpRateUnitOverallPower => profile.MaxPvpRateUnitPower,
                MissionType.AbsolutePvpRateGrade or MissionType.AbsolutePvpRateCurrentGrade or MissionType.AbsolutePvpRateRank or MissionType.AbsolutePvpRateExamBattleMaxScore => Contests.Contest.MissionValue(tx, mission),
                MissionType.AbsoluteRefineGrade => Refine.RefineRecords.BestCleared(tx, master, mission),
                MissionType.AbsoluteProduceCharacterEnding when mission.TargetIds3.Contains("TrueEnd") => TrueEndValue(mission, trueEnds, groupTypes),
                _ => null,
            };
            if (value is not { } v || v <= 0)
            {
                continue;
            }
            if (mission.Category == MissionCategory.Achievement && Data.Steps.GetValueOrDefault(mission.Id, []) is { Count: > 0 } achieved)
            {
                v = Math.Min(v, achieved.Max(s => s.Threshold));
            }
            var row = tx.Find<UserMission>(mission.Id);
            if (row is null || row.Progress < v)
            {
                Advance(tx, mission, row ?? Row(tx, mission), v);
            }
        }
    }

    private static long? TrueEndValue(Master.Mission mission, Dictionary<string, HashSet<ProduceType>> trueEnds, Dictionary<string, ProduceType> groupTypes)
    {
        if (mission.TargetIds2.Count == 0)
        {
            return trueEnds.Values.Sum(t => (long)t.Count);
        }
        var type = mission.TargetIds1.Count > 0 ? groupTypes.GetValueOrDefault(mission.TargetIds1[0]) : ProduceType.FirstStar;
        return trueEnds.GetValueOrDefault(mission.TargetIds2[0])?.Contains(type) == true ? 1 : null;
    }

    private UserMission Row(UserTransaction tx, Master.Mission mission)
    {
        return tx.Find<UserMission>(mission.Id) ?? new UserMission { MissionId = mission.Id, IsUnlock = Data.HomeMissions.Contains(mission.Id) };
    }

    private void Advance(UserTransaction tx, Master.Mission mission, UserMission row, long progress)
    {
        var steps = Data.Steps.GetValueOrDefault(mission.Id, []);
        if (mission.Category is MissionCategory.Daily or MissionCategory.Weekly && steps.Count > 0)
        {
            progress = Math.Min(progress, steps.Max(s => s.Threshold));
        }
        if (progress == row.Progress)
        {
            return;
        }
        var first = steps.Select(s => s.Threshold).DefaultIfEmpty(long.MaxValue).Min();
        if (row.Progress < first && progress >= first)
        {
            row.FirstThresholdClearTime = tx.Now.ToUnixTimeMilliseconds();
        }
        row.Progress = progress;
        tx.Put(row);
    }

    private static bool IsRefine(MissionType type) => type is >= MissionType.IncrementRefineClearSectionCount and <= MissionType.AbsoluteRefineGrade;

    private static bool Matches(Master.Mission mission, MissionEvent e)
    {
        if (mission.TargetIds1.Count > 0 && !mission.TargetIds1.Intersect(e.Ids1).Any()
            || mission.TargetIds2.Count > 0 && !mission.TargetIds2.Intersect(e.Ids2).Any()
            || mission.TargetIds3.Count > 0 && !mission.TargetIds3.Intersect(e.Ids3).Any())
        {
            return false;
        }
        return mission.TargetValue <= 0 || e.Grade != ResultGrade.Unknown && (int)e.Grade >= mission.TargetValue;
    }

    private sealed class Results
    {
        private readonly List<Common.RewardResult> _all = [];

        public IEnumerable<Common.RewardResult> All => _all;

        public void Add(Common.RewardResult result)
        {
            var same = _all.FirstOrDefault(r => r.ResourceType == result.ResourceType && r.ResourceId == result.ResourceId);
            if (same is null)
            {
                _all.Add(result.Clone());
                return;
            }
            same.Quantity += result.Quantity;
            same.AfterQuantity = result.AfterQuantity;
        }
    }

    private sealed record Step(long Threshold, IReadOnlyList<Common.Reward> Rewards, int MissionPoint);

    private sealed class Index
    {
        public Index(MasterStore master)
        {
            Missions = master.All<Master.Mission>().ToDictionary(m => m.Id, StringComparer.Ordinal);
            var tracked = Missions.Values.Where(m => Tracked.Contains(m.Category) && !m.IsEventMission || IsRefine(m.Type)).ToList();
            ByType = tracked.Where(m => m.Type.ToString().StartsWith("Increment", StringComparison.Ordinal)).GroupBy(m => m.Type).ToDictionary(g => g.Key, g => g.ToList());
            Absolute = tracked.Where(m => m.Type.ToString().StartsWith("Absolute", StringComparison.Ordinal)).ToList();
            Achievements = master.All<Master.Achievement>().ToDictionary(a => a.Id, StringComparer.Ordinal);
            MainTasks = master.All<Master.MainTask>().ToDictionary(t => t.MissionId, StringComparer.Ordinal);
            Steps = master.All<Master.MissionProgress>().Select(p => (p.MissionId, Step: new Step(p.Threshold, p.Rewards, p.MissionPoint)))
                .Concat(MainTasks.Values.Select(t => (t.MissionId, Step: new Step(t.Threshold, t.Rewards.Concat(t.AdditionalRewards).ToList(), 0))))
                .Concat(master.All<Master.AchievementProgress>().Select(p => (MissionId: p.AchievementId, Step: new Step(p.Threshold, p.Rewards, 0))))
                .GroupBy(x => x.MissionId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.Step).DistinctBy(s => s.Threshold).OrderBy(s => s.Threshold).ToList(), StringComparer.Ordinal);
            MasterAchievement = Missions.Values.Where(m => m.Type == MissionType.AbsoluteCharacterIdolAchievementCount && m.TargetIds1.Count > 0)
                .GroupBy(m => m.TargetIds1[0]).ToDictionary(g => g.Key, g => g.First().Id, StringComparer.Ordinal);
            var groups = master.All<Master.MissionGroup>().ToList();
            GroupPoint = groups.Where(g => g.MissionPointId.Length > 0).SelectMany(g => g.MissionIds.Select(id => (id, g.MissionPointId)))
                .DistinctBy(x => x.id).ToDictionary(x => x.id, x => x.MissionPointId, StringComparer.Ordinal);
            foreach (var mission in Missions.Values.Where(m => m.MissionGroupId.Length > 0 && !GroupPoint.ContainsKey(m.Id)))
            {
                if (groups.FirstOrDefault(g => g.Id == mission.MissionGroupId)?.MissionPointId is { Length: > 0 } pointId)
                {
                    GroupPoint[mission.Id] = pointId;
                }
            }
            var setting = master.All<Master.Setting>().First();
            HomeMissions = groups.Where(g => g.Id == setting.HomeDailyMissionGroupID || g.Id == setting.HomeWeeklyMissionGroupID).SelectMany(g => g.MissionIds).ToHashSet(StringComparer.Ordinal);
            PointReset = master.All<Master.MissionPoint>().ToDictionary(p => p.Id, p => p.ResetTimingType, StringComparer.Ordinal);
            PointRewards = master.All<Master.MissionPointRewardSet>().ToDictionary(p => (p.MissionPointId, p.Point));
        }

        public Dictionary<string, Master.Mission> Missions { get; }
        public Dictionary<string, Master.MainTask> MainTasks { get; }
        public Dictionary<MissionType, List<Master.Mission>> ByType { get; }
        public List<Master.Mission> Absolute { get; }
        public Dictionary<string, Master.Achievement> Achievements { get; }
        public Dictionary<string, List<Step>> Steps { get; }
        public Dictionary<string, string> MasterAchievement { get; }
        public Dictionary<string, string> GroupPoint { get; }
        public HashSet<string> HomeMissions { get; }
        public Dictionary<string, ResetTimingType> PointReset { get; }
        public Dictionary<(string, int), Master.MissionPointRewardSet> PointRewards { get; }
    }
}
