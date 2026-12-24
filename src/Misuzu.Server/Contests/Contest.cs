using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Api.Common;
using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Google.Protobuf.WellKnownTypes;
using Misuzu.Server.Handlers;
using Misuzu.Server.State;
using History = Campus.Common.Proto.Client.Api.PvpRateListHistoryResponse.Types.PvpRateHistory;
using Master = Campus.Common.Proto.Client.Master;
using SeasonResult = Campus.Common.Proto.Client.Api.PvpRateSeasonResult;

namespace Misuzu.Server.Contests;

public sealed class Contest(MasterStore master, ReplayStore replay, ContestSeasons seasons, ContestTeams teams, ContestRivals rivals, Random random)
{
    private const string StateTable = "Contest";
    private const string RivalTable = "ContestRivals";
    private const string MatchTable = "ContestMatch";
    private const string HistoryTable = "ContestHistory";
    private const string ReplayTable = "ContestReplay";
    public const PvpRateGrade TopGrade = PvpRateGrade._7;
    private const string Current = "current";
    private const string PlaysResetKey = "playsReset";
    private const string MaxScoreKey = "maxScore";
    private const string BestRankKey = "bestRank";
    private const int HistoryLimit = 30;
    private const int StageCount = 3;

    private readonly Master.Setting _setting = master.All<Master.Setting>().First();

    public static long MaxScore(UserTransaction tx) => tx.FindLocal<Int64Value>(StateTable, MaxScoreKey)?.Value ?? 0;

    public static SeasonResult? State(UserTransaction tx) => tx.FindLocal<SeasonResult>(StateTable, Current);

    public static void ForgetMemories(UserTransaction tx)
    {
        string Known(string id) => id.Length > 0 && tx.Find<UserMemory>(id) is null ? "" : id;
        var unit = tx.Single<UserPvpRateUnit>();
        var before = unit.Clone();
        foreach (var slot in unit.StageFormations.SelectMany(f => f.Slots))
        {
            slot.MainUserMemoryId = Known(slot.MainUserMemoryId);
            slot.SubUserMemoryId = Known(slot.SubUserMemoryId);
        }
        if (!unit.Equals(before))
        {
            tx.Put(unit);
        }
        foreach (var deck in tx.All<UserPvpRateDeck>())
        {
            var (main, sub) = (Known(deck.MainUserMemoryId), Known(deck.SubUserMemoryId));
            if (main != deck.MainUserMemoryId || sub != deck.SubUserMemoryId)
            {
                deck.MainUserMemoryId = main;
                deck.SubUserMemoryId = sub;
                tx.Put(deck);
            }
        }
    }

    public static void ResetPlays(UserTransaction tx)
    {
        var last = tx.AllLocal<History>(HistoryTable).Select(h => h.PlayTimeUnixMilli).DefaultIfEmpty(0).Max();
        tx.PutLocal(StateTable, new Int64Value { Value = Math.Max(tx.Now.ToUnixTimeMilliseconds(), last) }, PlaysResetKey);
    }

    public void SetGrade(UserTransaction tx, int grade)
    {
        if (grade < (int)PvpRateGrade._1 || grade > (int)TopGrade)
        {
            throw GameErrorException.Invalid($"contest grade must be 1-{(int)TopGrade}");
        }
        var row = tx.Single<UserPvpRate>();
        if (!row.IsInitializedCurrentSeason || State(tx) is not { } state || Number(state) != ContestSeasons.Number(tx.Now))
        {
            throw GameErrorException.Invalid("open Contest in the game once this season first");
        }
        if ((int)row.Grade == grade)
        {
            return;
        }
        row.Grade = (PvpRateGrade)grade;
        row.BestGrade = (PvpRateGrade)Math.Max((int)row.BestGrade, grade);
        ClearPhase(row);
        tx.Put(row);
        tx.DeleteLocal(RivalTable, Current);
        tx.DeleteLocal(MatchTable, Current);
        tx.MissionRefresh = true;
    }

    public void Sync(UserTransaction tx)
    {
        var row = tx.Single<UserPvpRate>();
        if (State(tx) is { } state && Number(state) == ContestSeasons.Number(tx.Now) || row.Grade == PvpRateGrade.Unknown || !row.IsInitializedCurrentSeason)
        {
            return;
        }
        row.IsInitializedCurrentSeason = false;
        ClearPhase(row);
        tx.Put(row);
    }

    public PvpRateSeasonTop Top(UserTransaction tx)
    {
        var number = ContestSeasons.Number(tx.Now);
        var row = tx.Single<UserPvpRate>();
        var state = State(tx);
        var playing = row.IsInitializedCurrentSeason && state is not null && Number(state) == number;
        return new PvpRateSeasonTop
        {
            StatusType = playing ? PvpRateSeasonStatusType.InTerm : PvpRateSeasonStatusType.NotAttended,
            Rate = playing ? state!.Rate : 0,
            Rank = playing ? rivals.Rank(state!.Rate, row.Grade, number, tx.Now) : 0,
            MaxDailyPlayCount = ContestSeasons.DailyPlayCount,
            RemainingDailyPlayCount = Remaining(tx),
            CurrentSeasonStartTime = ContestSeasons.Start(number),
            CurrentSeasonEndTime = ContestSeasons.End(number),
        };
    }

    public PvpRateInitializeResponse Initialize(UserTransaction tx)
    {
        var response = new PvpRateInitializeResponse();
        var number = ContestSeasons.Number(tx.Now);
        var row = tx.Single<UserPvpRate>();
        var state = State(tx) ?? Recorded(row, number);
        if (state is not null && Number(state) >= number && row.IsInitializedCurrentSeason)
        {
            return response;
        }
        var before = row.Grade == PvpRateGrade.Unknown ? PvpRateGrade._1 : row.Grade;
        var after = before;
        if (state is { Rate: > 0 } && Number(state) < number)
        {
            var played = Number(state);
            var closing = DateTimeOffset.FromUnixTimeMilliseconds(ContestSeasons.End(played) - 1);
            var rank = state.Rank > 0 ? state.Rank : rivals.Rank(state.Rate, before, played, closing);
            after = state.AfterGrade != PvpRateGrade.Unknown ? state.AfterGrade : Judge(before, state.Rate, played, closing);
            response.PreviousSeasonResult = new SeasonResult
            {
                SeasonStartTime = ContestSeasons.Start(played),
                SeasonEndTime = ContestSeasons.End(played),
                BeforeGrade = before,
                AfterGrade = after,
                Rank = rank,
                Rate = state.Rate,
                PrevSeasonGrade = before,
            };
            var bestKey = BestRankKey + (int)before;
            if (tx.FindLocal<Int64Value>(StateTable, bestKey) is not { } best || rank < best.Value)
            {
                tx.PutLocal(StateTable, new Int64Value { Value = rank }, bestKey);
            }
            foreach (var reward in ContestSeasons.RankReward(before, rank).Rewards)
            {
                Grants.Resource(tx, reward.ResourceType, reward.ResourceId, reward.Quantity);
                response.PreviousSeasonResult.Rewards.Add(reward);
            }
            response.IsChangedFormation = !teams.SlotCounts(before).SequenceEqual(teams.SlotCounts(after));
        }
        row.Grade = after;
        row.BestGrade = (PvpRateGrade)Math.Max((int)row.BestGrade, (int)after);
        row.IsInitializedCurrentSeason = true;
        ClearPhase(row);
        tx.Put(row);
        tx.PutLocal(StateTable, new SeasonResult { SeasonStartTime = ContestSeasons.Start(number) }, Current);
        tx.DeleteLocal(RivalTable, Current);
        tx.DeleteLocal(MatchTable, Current);
        foreach (var history in tx.AllLocal<History>(HistoryTable))
        {
            DeleteHistory(tx, history);
        }
        tx.MissionRefresh = true;
        return response;
    }

    public PvpRateGetResponse Get(UserTransaction tx)
    {
        var state = Open(tx);
        var number = Number(state);
        var row = tx.Single<UserPvpRate>();
        var config = seasons.Config(number);
        var response = new PvpRateGetResponse
        {
            StartTime = ContestSeasons.Start(number),
            EndTime = ContestSeasons.End(number),
            PvpRateConfigId = config.Id,
            PlayReward = new Reward { ResourceType = ResourceType.Item, ResourceId = ContestSeasons.CoinItemId, Quantity = ContestSeasons.PlayCoin },
            Grade = row.Grade,
            Rank = rivals.Rank(state.Rate, row.Grade, number, tx.Now),
            Rate = state.Rate,
            GradeUpRate = rivals.UpRate(row.Grade, number, tx.Now),
            GradeKeepRate = rivals.KeepRate(row.Grade, number, tx.Now),
            MaxDailyPlayCount = ContestSeasons.DailyPlayCount,
            RemainingDailyPlayCount = Remaining(tx),
            Meishi = ProfileHandlers.Simple(tx, replay, master).Meishi,
        };
        response.RateRewards.AddRange(ContestSeasons.RateRewards(row.Grade));
        response.RankRewards.AddRange(ContestSeasons.RankRewards(row.Grade));
        var match = Match(tx);
        if (IsPlaying(row) && match is null)
        {
            ClearPhase(row);
        }
        if (IsPlaying(row))
        {
            response.ExamBattleAutoRequest = match!.ExamBattleAutoRequest;
            response.SelfFormations.AddRange(match.SelfFormations);
            response.CurrentRival = match.Rival;
        }
        else
        {
            response.SelfFormations.AddRange(teams.Self(tx, config, row.Grade));
        }
        response.Rivals.AddRange(Rivals(tx, state, row, config));
        return response;
    }

    public PvpRateStartResponse Start(UserTransaction tx, PvpRateRivalType type)
    {
        var state = Open(tx);
        var row = tx.Single<UserPvpRate>();
        if (IsPlaying(row) && Match(tx) is not null)
        {
            throw GameErrorException.Invalid("a contest match is already open");
        }
        if (Remaining(tx) <= 0)
        {
            throw new GameErrorException(ErrorCode.ConditionInvalid, "no contest plays left today");
        }
        var config = seasons.Config(Number(state));
        var rival = Rivals(tx, state, row, config).FirstOrDefault(r => r.RivalType == type) ?? throw GameErrorException.Invalid($"no contest rival {type}");
        rival.Profile.Meishi = null;
        var self = teams.Self(tx, config, row.Grade);
        var response = new PvpRateStartResponse { ExamBattleAutoRequest = teams.Request(config, self, rival.Formations, random), Rival = rival };
        response.SelfFormations.AddRange(self);
        tx.PutLocal(MatchTable, response, Current);
        row.PhaseType = PvpRatePhaseType.BeforeFirstStage;
        row.SupportBonusPermyriad = self[0].Slots[0].SupportBonusPermyriad;
        tx.Put(row);
        return response;
    }

    public PvpRatePlayTestResponse PlayTest(UserTransaction tx)
    {
        var state = Open(tx);
        var config = seasons.Config(Number(state));
        var self = teams.Self(tx, config, tx.Single<UserPvpRate>().Grade);
        var response = new PvpRatePlayTestResponse { ExamBattleAutoRequest = teams.Request(config, self, null, random) };
        foreach (var slot in self.SelectMany(f => f.Slots))
        {
            var replaced = slot.ProduceCardConversions.Select(c => c.BeforeProduceCardId).ToHashSet(StringComparer.Ordinal);
            foreach (var cards in new[] { slot.MainMemory, slot.SubMemory }.Where(m => m is not null).Select(m => m.ExamBattleProduceCards))
            {
                foreach (var card in cards.Where(c => replaced.Contains(c.Id)).ToList())
                {
                    cards.Remove(card);
                }
            }
        }
        response.SelfFormations.AddRange(self);
        return response;
    }

    public PvpRateEndResponse End(UserTransaction tx, IReadOnlyList<ExamBattleAutoStageResult> results)
    {
        var match = Match(tx) ?? throw GameErrorException.Invalid("no contest match is open");
        var state = State(tx) ?? throw GameErrorException.Invalid("contest season is not open");
        var number = Number(state);
        var row = tx.Single<UserPvpRate>();
        var record = Settle(match.ExamBattleAutoRequest, results, seasons.Config(number), teams.SlotCounts(row.Grade), out var wins);
        var win = wins.Count(w => w) > wins.Count(w => !w);
        var add = win ? match.Rival.EarnedRate : ContestSeasons.LossRate(state.Rate);
        var before = state.Rate;
        state.Rate += add;
        var rank = rivals.Rank(state.Rate, row.Grade, number, tx.Now);
        tx.PutLocal(StateTable, state, Current);

        var reached = ContestSeasons.RateRewards(row.Grade).Where(r => r.Rate > before && r.Rate <= state.Rate).ToList();
        foreach (var reward in reached.Where(r => r.Reward.ResourceType != ResourceType.Item))
        {
            Grants.Resource(tx, reward.Reward.ResourceType, reward.Reward.ResourceId, reward.Reward.Quantity);
        }
        var response = new PvpRateEndResponse
        {
            AddRate = add,
            AfterRate = state.Rate,
            AfterRank = rank,
            FanCount = ContestSeasons.Fans(row.Grade, win),
            PlayReward = Grants.Item(tx, ContestSeasons.CoinItemId, ContestSeasons.PlayCoin + reached.Where(r => r.Reward.ResourceType == ResourceType.Item).Sum(r => r.Reward.Quantity)),
        };
        response.PlayReward.IsNew = false;
        response.RateRewards.AddRange(reached);

        AddFans(tx, match, response.FanCount);
        Track(tx, match, win);
        var best = results.SelectMany(s => s.SelfPlayers).Select(p => (long)p.Score).DefaultIfEmpty(0).Max();
        if (best > MaxScore(tx))
        {
            tx.PutLocal(StateTable, new Int64Value { Value = best }, MaxScoreKey);
        }
        Save(tx, match, record, wins, win);
        tx.DeleteLocal(MatchTable, Current);
        tx.DeleteLocal(RivalTable, Current);
        ClearPhase(row);
        tx.Put(row);
        tx.MissionRefresh = true;
        return response;
    }

    public PvpRateListRankingResponse Ranking(UserTransaction tx)
    {
        var state = Open(tx);
        var number = Number(state);
        var row = tx.Single<UserPvpRate>();
        var self = new PvpRateRankingUser { Profile = ProfileHandlers.Simple(tx, replay, master) };
        if (state.Rate > 0)
        {
            self.Rate = state.Rate;
            self.Rank = rivals.Rank(state.Rate, row.Grade, number, tx.Now);
            self.Formations.AddRange(teams.Self(tx, seasons.Config(number), row.Grade));
        }
        var response = new PvpRateListRankingResponse { Self = self };
        response.Users.AddRange(rivals.Ranking(self, row.Grade, number, tx.Now, Math.Max(1, _setting.PvpRateRankingDisplayCount)));
        return response;
    }

    public PvpRateListHistoryResponse Histories(UserTransaction tx)
    {
        Open(tx);
        var response = new PvpRateListHistoryResponse();
        response.Histories.AddRange(tx.AllLocal<History>(HistoryTable).OrderBy(h => h.PlayTimeUnixMilli));
        return response;
    }

    public PvpRateGetHistoryResponse Replay(UserTransaction tx, long playTime)
    {
        return new PvpRateGetHistoryResponse
        {
            ExamBattleResult = tx.FindLocal<PvpRateExamBattleResult>(ReplayTable, playTime)
                ?? throw new GameErrorException(ErrorCode.HistoryNotFound, $"no contest match at {playTime}"),
        };
    }

    public void UpdateUnit(UserTransaction tx, IReadOnlyList<PvpRateSetupUnitStageFormation> formations)
    {
        var state = Open(tx);
        var row = tx.Single<UserPvpRate>();
        if (formations.Count != StageCount || formations.Select(f => f.Stage).Distinct().Count() != StageCount)
        {
            throw GameErrorException.Invalid("a contest unit needs three stages");
        }
        var unit = new UserPvpRateUnit();
        unit.StageFormations.AddRange(formations.Select(f => f.Clone()));
        tx.Put(unit);
        ForgetMemories(tx);
        var power = teams.Power(teams.Self(tx, seasons.Config(Number(state)), row.Grade), false);
        var profile = tx.Single<UserProfile>();
        if (power > profile.MaxPvpRateUnitPower)
        {
            profile.MaxPvpRateUnitPower = power;
            tx.Put(profile);
            tx.MissionRefresh = true;
        }
    }

    public void UpdateDeck(UserTransaction tx, PvpRateUpdateUserPvpRateDeckRequest request)
    {
        if (request.Number < 1 || request.Number > _setting.PvpRateMaxDeckCount)
        {
            throw GameErrorException.Invalid($"contest template {request.Number}");
        }
        var deck = new UserPvpRateDeck { Number = request.Number, Name = request.Name, MainUserMemoryId = request.MainUserMemoryId, SubUserMemoryId = request.SubUserMemoryId };
        if (request.RecommendType == DeckRecommendType.Reset)
        {
            if (tx.Find<UserPvpRateDeck>(request.Number) is { } stored)
            {
                tx.Delete(stored);
            }
            return;
        }
        tx.Put(deck);
        ForgetMemories(tx);
    }

    public static long? MissionValue(UserTransaction tx, Master.Mission mission)
    {
        var row = tx.Single<UserPvpRate>();
        return mission.Type switch
        {
            MissionType.AbsolutePvpRateGrade => (int)row.BestGrade >= mission.TargetValue ? 1 : 0,
            MissionType.AbsolutePvpRateCurrentGrade => (int)row.Grade >= mission.TargetValue ? 1 : 0,
            MissionType.AbsolutePvpRateRank => Enumerable.Range(1, (int)PvpRateGrade._8)
                .Where(grade => mission.TargetIds1.Count == 0 || mission.TargetIds1.Contains($"{grade}"))
                .Any(grade => tx.FindLocal<Int64Value>(StateTable, BestRankKey + grade) is { Value: > 0 } best && best.Value <= mission.TargetValue) ? 1 : 0,
            MissionType.AbsolutePvpRateExamBattleMaxScore => MaxScore(tx),
            _ => null,
        };
    }

    public static PvpRateExamBattleResult Settle(ExamBattleAutoRequest request, IReadOnlyList<ExamBattleAutoStageResult> results, Master.PvpRateConfig config, IReadOnlyList<int> slotCounts, out List<bool> wins)
    {
        if (results.Count != request.Stages.Count)
        {
            throw GameErrorException.Invalid($"contest result with {results.Count} stages");
        }
        var record = new PvpRateExamBattleResult { ExamBattleAutoRequest = request.Clone() };
        wins = [];
        for (var i = 0; i < results.Count; i++)
        {
            var stage = record.ExamBattleAutoRequest.Stages[i];
            Fill(stage.SelfPlayers, results[i].SelfPlayers);
            Fill(stage.RivalPlayers, results[i].RivalPlayers);
            var ranked = stage.SelfPlayers.Concat(stage.RivalPlayers).OrderByDescending(p => p.Score).ToList();
            for (var rank = 0; rank < ranked.Count; rank++)
            {
                ranked[rank].Rank = rank + 1;
            }
            var bonus = slotCounts[i] >= 2 && ranked.Count > 0 ? (int)((long)ranked[0].Score * config.ExamBattleFirstRankBonusPermil / 1000) : 0;
            var selfFirst = ranked.Count > 0 && stage.SelfPlayers.Any(p => ReferenceEquals(p, ranked[0]));
            var self = stage.SelfPlayers.Sum(p => p.Score) + (selfFirst ? bonus : 0);
            var rival = stage.RivalPlayers.Sum(p => p.Score) + (selfFirst ? 0 : bonus);
            record.SelfStageResultScoreList.Add(self);
            record.RivalStageResultScoreList.Add(rival);
            wins.Add(self > rival || self == rival && selfFirst);
        }
        return record;
    }

    private static void Fill(IList<ExamBattleAutoPlayer> players, IList<ExamBattleAutoStageResult.Types.Player> scores)
    {
        if (players.Count != scores.Count || scores.Any(s => s.Score < 0))
        {
            throw GameErrorException.Invalid("contest result does not match the open match");
        }
        foreach (var (player, score) in players.Zip(scores))
        {
            player.Score = score.Score;
            player.VocalScore = score.VocalScore;
            player.DanceScore = score.DanceScore;
            player.VisualScore = score.VisualScore;
            player.SelectIndexList.Clear();
            player.SelectIndexList.AddRange(score.List);
        }
    }

    private SeasonResult Open(UserTransaction tx)
    {
        if (State(tx) is null || !tx.Single<UserPvpRate>().IsInitializedCurrentSeason)
        {
            Initialize(tx);
        }
        return State(tx)!;
    }

    private List<PvpRateRival> Rivals(UserTransaction tx, SeasonResult state, UserPvpRate row, Master.PvpRateConfig config)
    {
        if (tx.FindLocal<PvpRateGetResponse>(RivalTable, Current) is { } stored && (IsPlaying(row) || row.PhaseType == PvpRatePhaseType.MatchedRivals))
        {
            return stored.Rivals.ToList();
        }
        var last = tx.AllLocal<History>(HistoryTable).TakeLast(3).Select(h => h.RivalPublicUserId).ToHashSet(StringComparer.Ordinal);
        var power = teams.Power(teams.Self(tx, config, row.Grade), true);
        var picked = rivals.Pick(tx.Single<User>().PublicUserId, power, state.Rate, row.Grade, last, random);
        var set = new PvpRateGetResponse();
        set.Rivals.AddRange(picked);
        tx.PutLocal(RivalTable, set, Current);
        if (!IsPlaying(row))
        {
            row.PhaseType = PvpRatePhaseType.MatchedRivals;
            row.RivalMatchTime = tx.Now.ToUnixTimeMilliseconds();
            tx.Put(row);
        }
        return picked;
    }

    private void Save(UserTransaction tx, PvpRateStartResponse match, PvpRateExamBattleResult record, List<bool> wins, bool win)
    {
        var stored = tx.AllLocal<History>(HistoryTable).OrderBy(h => h.PlayTimeUnixMilli).ToList();
        var history = new History
        {
            PlayTimeUnixMilli = Math.Max(tx.Now.ToUnixTimeMilliseconds(), stored.Count > 0 ? stored[^1].PlayTimeUnixMilli + 1 : 0),
            RivalPublicUserId = match.Rival.Profile.PublicUserId,
            RivalName = match.Rival.Profile.Name,
            IsWin = win,
            BadgeId = match.Rival.Profile.BadgeId,
        };
        history.SelfFormations.AddRange(match.SelfFormations);
        history.RivalFormations.AddRange(match.Rival.Formations);
        history.IsWinStages.AddRange(wins);
        tx.PutLocal(HistoryTable, history, history.PlayTimeUnixMilli);
        tx.PutLocal(ReplayTable, record, history.PlayTimeUnixMilli);
        foreach (var old in stored.Take(stored.Count + 1 - HistoryLimit))
        {
            DeleteHistory(tx, old);
        }
    }

    private static void DeleteHistory(UserTransaction tx, History history)
    {
        tx.DeleteLocal(HistoryTable, history.PlayTimeUnixMilli);
        tx.DeleteLocal(ReplayTable, history.PlayTimeUnixMilli);
    }

    private static void AddFans(UserTransaction tx, PvpRateStartResponse match, int fans)
    {
        var profile = tx.Single<UserProfile>();
        foreach (var group in Members(match))
        {
            var character = tx.Find<UserCharacter>(group.Key) ?? new UserCharacter { CharacterId = group.Key };
            character.FanCount += (long)fans * group.Count();
            tx.Put(character);
            profile.TotalFanCount += (long)fans * group.Count();
        }
        tx.Put(profile);
    }

    private static void Track(UserTransaction tx, PvpRateStartResponse match, bool win)
    {
        tx.Track(MissionType.IncrementPvpRatePlayCount, 1);
        tx.Track(MissionType.IncrementPvpRateWinCount, win ? 1 : 0);
        foreach (var group in Members(match))
        {
            tx.Track(MissionType.IncrementPvpRateCharacterPlayCount, group.Count(), null, [group.Key]);
            tx.Track(MissionType.IncrementPvpRateCharacterWinCount, win ? group.Count() : 0, null, [group.Key]);
        }
    }

    private static List<IGrouping<string, string>> Members(PvpRateStartResponse match)
    {
        return match.SelfFormations.SelectMany(f => f.Slots).Where(ContestTeams.IsFilled).Select(s => s.MainMemory.CharacterId).GroupBy(id => id, StringComparer.Ordinal).ToList();
    }

    private static int Remaining(UserTransaction tx)
    {
        var today = Counters.Day(tx.Now);
        var reset = tx.FindLocal<Int64Value>(StateTable, PlaysResetKey)?.Value ?? 0;
        return Math.Max(0, ContestSeasons.DailyPlayCount - tx.AllLocal<History>(HistoryTable).Count(h => h.PlayTimeUnixMilli > reset && Counters.Day(h.PlayTimeUnixMilli) == today));
    }

    private PvpRateGrade Judge(PvpRateGrade grade, int rate, int number, DateTimeOffset closing)
    {
        var up = rivals.UpRate(grade, number, closing);
        if (up > 0 && rate >= up)
        {
            return grade + 1;
        }
        return rate < rivals.KeepRate(grade, number, closing) ? grade - 1 : grade;
    }

    private SeasonResult? Recorded(UserPvpRate row, int number)
    {
        var result = replay.Every("/client.api.PvpRate/Initialize").OfType<PvpRateInitializeResponse>().Select(r => r.PreviousSeasonResult).LastOrDefault(r => r is not null);
        return result is not null && result.BeforeGrade == row.Grade && ContestSeasons.Number(result.SeasonStartTime) < number ? result.Clone() : null;
    }

    private static PvpRateStartResponse? Match(UserTransaction tx) => tx.FindLocal<PvpRateStartResponse>(MatchTable, Current);

    private static int Number(SeasonResult state) => ContestSeasons.Number(state.SeasonStartTime);

    private static bool IsPlaying(UserPvpRate row) => row.PhaseType >= PvpRatePhaseType.BeforeFirstStage;

    private static void ClearPhase(UserPvpRate row)
    {
        row.PhaseType = PvpRatePhaseType.Unknown;
        row.RivalMatchTime = 0;
        row.SupportBonusPermyriad = 0;
    }
}
