using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.State;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public static class Audition
{
    public static bool IsAudition(ProduceStepType type) => type is ProduceStepType.AuditionMid1 or ProduceStepType.AuditionMid2 or ProduceStepType.AuditionFinal;

    public static void Prepare(ProduceRun run, UserProduceProgressSchedule schedule, int selectNumber)
    {
        var p = run.Progress;
        var max = Math.Max(1, schedule.MaxAuditionStepSelectNumber);
        var select = Math.Clamp(selectNumber <= 0 ? 1 : selectNumber, 1, max);
        p.StepId = p.StepType.ToString();
        p.StepSelectNumber = select;
        schedule.StepSelectNumber = select;
        p.Status = ProduceProgressStatus.BeforeAuditionRefresh;
        run.Transaction.Put(new UserProduceProgressAudition { Status = ProduceProgressAuditionStatusType.ReadyForExamBattle, StepSelectNumber = 1 });
    }

    public static (int Before, int After) Refresh(ProduceRun run)
    {
        var p = run.Progress;
        var before = p.Stamina;
        run.ChangeStamina(p.MaxStamina * run.Setting.BeforeAuditionRefreshStaminaRecoveryPermil / 1000);
        SkillEngine.Fire(run, new TriggerContext(ProducePhaseType.EndBeforeAuditionRefresh), run.Logger);
        var letter = Letter(run, p.StepType);
        if (EventEngine.CharacterEvent(run, $"before-audition-{letter}") is { } story)
        {
            EventEngine.Begin(run, story, ProduceProgressStatus.BeforeStepCharacterEvent);
        }
        else
        {
            p.Status = ProduceProgressStatus.StepAction;
        }
        return (before, p.Stamina);
    }

    public static void Start(ProduceRun run)
    {
        var p = run.Progress;
        if (p.HasInterruptedBefore && Row(run).Status == ProduceProgressAuditionStatusType.InProgressExamBattle)
        {
            p.ExamSeedValue = run.Random.Next(1, int.MaxValue);
            return;
        }
        SkillEngine.Fire(run, new TriggerContext(ProducePhaseType.StartAudition), run.Logger);
        SkillEngine.Fire(run, new TriggerContext(StartPhase(p.StepType)), run.Logger);
        if (p.StepType != ProduceStepType.AuditionFinal)
        {
            SkillEngine.Fire(run, new TriggerContext(ProducePhaseType.StartAuditionMid), run.Logger);
        }
        var row = Row(run);
        row.Status = ProduceProgressAuditionStatusType.InProgressExamBattle;
        Weigh(run, row);
        run.Transaction.Put(row);
        p.InProgressStep = true;
        p.ExamSeedValue = run.Random.Next(1, int.MaxValue);
    }

    private static int PointPermil(ProduceRun run)
    {
        if (!Hif.IsFinal(run))
        {
            return 0;
        }
        return run.Progress.StepType == ProduceStepType.AuditionFinal ? 1000 : 1200;
    }

    public static void EndExamBattle(ProduceRun run, ExamBattleResult result, IEnumerable<(int Number, int Score)> npcs)
    {
        var row = Row(run);
        var difficulty = Difficulty(run, run.Progress.StepType, run.Progress.StepSelectNumber);
        var threshold = Math.Max(1, difficulty?.RankThreshold ?? 1);
        row.Status = result.Rank >= 1 && result.Rank <= threshold ? ProduceProgressAuditionStatusType.ExamBattleSuccess : ProduceProgressAuditionStatusType.ExamBattleFailure;
        row.Rank = result.Rank;
        row.Score = result.Score;
        row.Stamina = result.Stamina;
        row.ProduceDrinkIds.Clear();
        row.ProduceDrinkIds.AddRange(result.ProduceDrinkIds);
        row.ProduceItemIds.Clear();
        row.ProduceItemFireCounts.Clear();
        foreach (var item in result.ProduceItems)
        {
            row.ProduceItemIds.Add(item.ProduceItemId);
            row.ProduceItemFireCounts.Add(item.FireCount);
        }
        row.AuditionNpcs.Clear();
        var pointPermil = PointPermil(run);
        row.AuditionNpcs.AddRange(npcs.Select(n => new AuditionNpcResult { Number = n.Number, Score = n.Score, Point = (int)((long)n.Score * pointPermil / 1000) }));
        row.Point = (int)((long)result.Score * pointPermil / 1000);
        run.Transaction.Put(row);
        run.Transaction.PutLocal(ScoreTable, new ExamBattleResult { VocalScore = result.VocalScore, DanceScore = result.DanceScore, VisualScore = result.VisualScore }, "current");
        ExamReplays.End(run, result.ExamActions);
    }

    private const string ScoreTable = "ProduceAuditionScore";

    private static void Grow(ProduceRun run, UserProduceProgressAudition row)
    {
        var p = run.Progress;
        var stored = run.Transaction.FindLocal<ExamBattleResult>(ScoreTable, "current");
        run.Transaction.DeleteLocal(ScoreTable, "current");
        if (p.ProduceGroupId != "produce_group-002" || stored is null)
        {
            return;
        }
        var scores = (Vocal: stored.VocalScore, Dance: stored.DanceScore, Visual: stored.VisualScore);
        var baseline = Difficulty(run, p.StepType, p.StepSelectNumber)?.ParameterBaseLine ?? 200;
        var growth = new ProduceLessonGrowthResult();
        foreach (var (type, score) in new[] { (ProduceParameterType.Vocal, scores.Vocal), (ProduceParameterType.Dance, scores.Dance), (ProduceParameterType.Visual, scores.Visual) })
        {
            if (score <= 0)
            {
                continue;
            }
            var gain = Math.Min(baseline / 2, (int)Math.Round(Math.Sqrt(score)));
            var bonus = gain * run.GrowthRate(type) / 1000;
            var extra = (gain + bonus) * p.AuditionParameterGrowthRatePermil / 1000;
            var applied = run.AddParameter(type, gain + bonus + extra);
            (gain, bonus, extra) = ProduceRun.FitGrowth(gain, bonus, extra, applied);
            switch (type)
            {
                case ProduceParameterType.Vocal:
                    growth.Vocal = gain;
                    growth.GrowthRateBonusVocal = bonus;
                    growth.AuditionParameterGrowthRateVocal = extra;
                    break;
                case ProduceParameterType.Dance:
                    growth.Dance = gain;
                    growth.GrowthRateBonusDance = bonus;
                    growth.AuditionParameterGrowthRateDance = extra;
                    break;
                default:
                    growth.Visual = gain;
                    growth.GrowthRateBonusVisual = bonus;
                    growth.AuditionParameterGrowthRateVisual = extra;
                    break;
            }
        }
        p.LessonGrowthResult = growth;
    }

    public static void Continue(ProduceRun run, int selectNumber)
    {
        var p = run.Progress;
        var row = Row(run);
        if (row.Status is not (ProduceProgressAuditionStatusType.ExamBattleSuccess or ProduceProgressAuditionStatusType.ExamBattleFailure) || row.Rank == 1)
        {
            throw GameErrorException.Invalid("the audition can not be retried");
        }
        if (p.ContinueCount >= run.Setting.ContinueCount)
        {
            throw GameErrorException.Invalid("no retries left");
        }
        var setting = run.Master.All<Master.Setting>().First();
        if (Counters.DailyCount(run.Transaction, CountType.ProduceContinue) >= setting.ProduceDailyFreeContinueCount)
        {
            Inventory.Consume(run.Transaction, setting.ProduceContinueItemID, 1);
        }
        Counters.Increment(run.Transaction, CountType.ProduceContinue);
        p.ContinueCount++;
        var schedule = run.Transaction.All<UserProduceProgressSchedule>().First(s => s.StepNumber == p.StepNumber);
        if (selectNumber > 0)
        {
            p.StepSelectNumber = Math.Clamp(selectNumber, 1, Math.Max(1, schedule.MaxAuditionStepSelectNumber));
            schedule.StepSelectNumber = p.StepSelectNumber;
            run.Transaction.Put(schedule);
        }
        row.Status = ProduceProgressAuditionStatusType.InProgressExamBattle;
        row.Rank = 0;
        row.Score = 0;
        row.Point = 0;
        row.Stamina = 0;
        row.ProduceDrinkIds.Clear();
        row.ProduceItemIds.Clear();
        row.ProduceItemFireCounts.Clear();
        row.AuditionNpcs.Clear();
        Weigh(run, row);
        run.Transaction.Put(row);
        p.ExamSeedValue = run.Random.Next(1, int.MaxValue);
        ExamReplays.Begin(run);
    }

    public static (List<ProduceRewardResult> Rewards, List<ProduceMemoryRewardResult> MemoryRewards) End(ProduceRun run)
    {
        var p = run.Progress;
        var row = Row(run);
        if (row.Status is not (ProduceProgressAuditionStatusType.ExamBattleSuccess or ProduceProgressAuditionStatusType.ExamBattleFailure))
        {
            throw GameErrorException.Invalid("the audition has no result yet");
        }
        var success = row.Status == ProduceProgressAuditionStatusType.ExamBattleSuccess;
        var type = p.StepType;
        Grow(run, row);
        p.Stamina = Math.Clamp(row.Stamina, 0, p.MaxStamina);
        p.ProduceDrinkIds.Clear();
        p.ProduceDrinkIds.AddRange(row.ProduceDrinkIds);
        for (var i = 0; i < row.ProduceItemIds.Count && i < row.ProduceItemFireCounts.Count; i++)
        {
            var item = p.ProduceItems.FirstOrDefault(x => x.ProduceItemId == row.ProduceItemIds[i] && x.FireCount <= row.ProduceItemFireCounts[i]);
            if (item is not null)
            {
                item.FireCount = row.ProduceItemFireCounts[i];
            }
        }
        p.Auditions.Add(new UserProduceProgress.Types.AuditionResult { AuditionStepType = type, SelectNumber = p.StepSelectNumber, Rank = row.Rank, Score = row.Score, Point = row.Point });
        var schedule = run.Transaction.All<UserProduceProgressSchedule>().First(s => s.StepNumber == p.StepNumber);
        schedule.AuditionRank = row.Rank;
        schedule.AuditionNpcs.Clear();
        schedule.AuditionNpcs.AddRange(row.AuditionNpcs);
        run.Transaction.Put(schedule);

        var rewards = new List<ProduceRewardResult>();
        if (p.ProduceGroupId == "produce_group-002")
        {
            var vote = success ? VoteReward(run, row) : 0;
            p.VoteCount += vote;
            var reward = new ProduceRewardResult { ResourceType = ProduceResourceType.Vote };
            if (vote > 0)
            {
                reward.Quantity = vote;
            }
            rewards.Add(reward);
        }
        if (Hif.Is(run) && StarReward(p.ProduceId, type, row.Score, Difficulty(run, type, p.StepSelectNumber)?.BaseScore ?? 0) is > 0 and var stars)
        {
            stars = stars * (1000 + p.StarPermil) / 1000;
            p.Star += stars;
            rewards.Add(new ProduceRewardResult { ResourceType = ProduceResourceType.Star, Quantity = stars });
        }
        if (success && RushRun.FinishAudition(run, type) is { } gold)
        {
            rewards.Add(gold);
        }

        SkillEngine.Fire(run, new TriggerContext(ProducePhaseType.EndAudition), run.Logger);
        SkillEngine.Fire(run, new TriggerContext(EndPhase(type)), run.Logger);
        if (type != ProduceStepType.AuditionFinal)
        {
            SkillEngine.Fire(run, new TriggerContext(ProducePhaseType.EndAuditionMid), run.Logger);
        }

        var memoryRewards = new List<ProduceMemoryRewardResult>();
        if (!Hif.IsFinal(run) && type != ProduceStepType.AuditionFinal && p.Auditions.Count(a => a.AuditionStepType != ProduceStepType.AuditionFinal) == 1)
        {
            memoryRewards.AddRange(MemoryCards(run));
        }

        run.Transaction.Put(new UserProduceProgressAudition { StepSelectNumber = 1 });
        p.InProgressStep = false;
        p.ExamStatusEnchants.Clear();
        p.ExamSeedValue = 0;
        if (type == ProduceStepType.AuditionFinal && success && (FirstStar.Is(run) || Hif.Is(run)) && EventEngine.CharacterEvent(run, FirstStar.Is(run) ? $"after-audition-final-normal-{Math.Clamp(row.Rank, 1, 4):00}" : "after-audition-final-normal") is { } finalStory)
        {
            p.IsFailedProduce = false;
            EventEngine.Begin(run, finalStory, ProduceProgressStatus.AfterStepAuditionCharacterEvent);
        }
        else if (type == ProduceStepType.AuditionFinal && !success && Hif.Is(run) && Hif.StoryEvent(run, "failure") is { } failureStory)
        {
            p.IsFailedProduce = true;
            EventEngine.Begin(run, failureStory, ProduceProgressStatus.CharacterEventFailure);
        }
        else if (type == ProduceStepType.AuditionFinal)
        {
            p.IsFailedProduce = !success;
            p.Status = ProduceProgressStatus.StartBeforeLiveEvaluation;
            p.EffectStepType = ProduceStepType.Unknown;
            p.EffectStepId = "";
        }
        else if (!success)
        {
            p.IsFailedProduce = true;
            var story = EventEngine.CharacterEvent(run, "after-audition-mid-failure");
            if (story is not null)
            {
                EventEngine.Begin(run, story, ProduceProgressStatus.CharacterEventFailure);
            }
            else
            {
                p.Status = ProduceProgressStatus.CharacterEventFailure;
            }
        }
        else
        {
            var letter = Letter(run, type);
            var hardest = p.StepSelectNumber >= Math.Max(1, schedule.MaxAuditionStepSelectNumber);
            var story = Hif.Is(run) ? Hif.AfterAuditionStory(run, type)
                : FirstStar.Is(run)
                ? EventEngine.CharacterEvent(run, $"after-audition-{letter}-normal-{Math.Clamp(row.Rank, 1, 4):00}")
                : EventEngine.CharacterEvent(run, $"after-audition-{letter}-normal-{(hardest ? "02" : "03")}") ?? EventEngine.CharacterEvent(run, $"after-audition-{letter}");
            if (story is not null)
            {
                EventEngine.Begin(run, story, ProduceProgressStatus.AfterStepAuditionCharacterEvent);
            }
            else
            {
                run.SelectNextStep();
            }
        }
        return (rewards, memoryRewards);
    }

    public static Master.ProduceStepAuditionDifficulty? Difficulty(ProduceRun run, ProduceStepType type, int number)
    {
        var p = run.Progress;
        var rows = run.Master.All<Master.ProduceStepAuditionDifficulty>().Where(d => d.ProduceId == p.ProduceId && d.StepType == type && d.Number == number).ToList();
        return rows.FirstOrDefault(d => d.Id.EndsWith("-" + p.IdolCardId, StringComparison.Ordinal))
            ?? rows.FirstOrDefault(d => d.Id.EndsWith("-" + p.CharacterId, StringComparison.Ordinal))
            ?? rows.FirstOrDefault();
    }

    private static IEnumerable<ProduceMemoryRewardResult> MemoryCards(ProduceRun run)
    {
        foreach (var memory in run.Memories)
        {
            var card = memory.Memory?.ProduceCard;
            if (card is null || card.Id.Length == 0 || memory.Memory!.ProduceCardPhaseType != ProduceMemoryProduceCardPhaseType.EndAuditionMid)
            {
                continue;
            }
            var added = run.AddCard(card.Id, card.UpgradeCount, ProduceResourceOriginType.MemoryAbility);
            added.Customizes.AddRange(card.Customizes);
            run.Transaction.Put(added);
            var provided = new ProduceRewardResult { ResourceType = ProduceResourceType.ProduceCard, ResourceId = card.Id, Quantity = 1 };
            if (card.UpgradeCount > 0)
            {
                provided.ResourceLevel = card.UpgradeCount;
            }
            provided.Customizes.AddRange(card.Customizes);
            var result = new ProduceMemoryRewardResult { Origin = new ProduceTriggerOrigin { OriginType = ProduceTriggerOriginType.Memory, OriginOwnerId = memory.UserMemoryId } };
            result.ProvidedRewards.Add(provided);
            yield return result;
        }
    }

    private static UserProduceProgressAudition Row(ProduceRun run)
    {
        return run.Transaction.All<UserProduceProgressAudition>().FirstOrDefault() ?? new UserProduceProgressAudition { StepSelectNumber = 1 };
    }

    private static void Weigh(ProduceRun run, UserProduceProgressAudition row)
    {
        var p = run.Progress;
        row.StepSelectNumber = p.StepSelectNumber;
        var difficulty = Difficulty(run, p.StepType, p.StepSelectNumber);
        var config = difficulty is null ? null : run.Master.All<Master.ProduceExamBattleConfig>().FirstOrDefault(c => c.Id == difficulty.ProduceExamBattleConfigId);
        var scoreId = config?.ProduceExamBattleScoreConfigId ?? "";
        var bonus = 1000 + p.AuditionEffectParameterBonusPermil;
        row.VocalPermil = Curve(run, scoreId, p.Vocal * bonus / 1000, c => c.VocalPermil);
        row.DancePermil = Curve(run, scoreId, p.Dance * bonus / 1000, c => c.DancePermil);
        row.VisualPermil = Curve(run, scoreId, p.Visual * bonus / 1000, c => c.VisualPermil);
        if (p.ProduceGroupId == "produce_group-002" && difficulty is { VoteCountBaseLine: > 0 })
        {
            row.VoteBonusPermil = Math.Clamp(800 + (int)((long)(p.VoteCount - difficulty.VoteCountBaseLine) * 350 / difficulty.VoteCountBaseLine), 500, 1500);
        }
        if (Hif.Is(run) && difficulty is { StarScoreBonusBaseLine: > 0 })
        {
            row.StarBonusPermil = StarBonus(p.Star, difficulty.StarScoreBonusBaseLine);
        }
    }

    public static int StarReward(string produceId, ProduceStepType type, long score, long baseScore)
    {
        var (stars, usual) = (produceId, type) switch
        {
            ("produce-007", ProduceStepType.AuditionMid1) => (38, 2107L),
            ("produce-007", ProduceStepType.AuditionMid2) => (98, 2072L),
            ("produce-007", ProduceStepType.AuditionFinal) => (77, 1201L),
            ("produce-008", ProduceStepType.AuditionMid1) => (47, 381L),
            ("produce-008", ProduceStepType.AuditionFinal) => (33, 283L),
            _ => (0, 0L),
        };
        if (stars == 0 || baseScore <= 0)
        {
            return stars;
        }
        var permil = Math.Max(0, score) * 1000 / baseScore;
        return (int)(stars * Math.Clamp(500 + 500 * permil / usual, 500, 1500) / 1000);
    }

    private static readonly (int Target, int Full)[] StarScale = [(50, 11500), (200, 34487), (400, 61487), (600, 86984), (800, 112432)];

    public static int StarBonus(int star, int target)
    {
        if (star < target)
        {
            return 500 + 500 * star / target;
        }
        var above = StarScale.FirstOrDefault(s => s.Target >= target, StarScale[^1]);
        var full = above.Full * (long)target / above.Target;
        return (int)Math.Min(2000, 1000 + (star - target) * 100_000L / Math.Max(1, full - target * 100L));
    }

    private static int Curve(ProduceRun run, string scoreConfigId, int parameter, Func<Master.ProduceExamBattleScoreConfig, int> permil)
    {
        var points = run.Master.All<Master.ProduceExamBattleScoreConfig>().Where(c => c.Id == scoreConfigId).OrderBy(c => c.Parameter).ToList();
        if (points.Count == 0)
        {
            return 1000;
        }
        if (parameter <= points[0].Parameter)
        {
            return permil(points[0]);
        }
        for (var i = 1; i < points.Count; i++)
        {
            if (parameter <= points[i].Parameter)
            {
                var (x0, y0, x1, y1) = (points[i - 1].Parameter, permil(points[i - 1]), points[i].Parameter, permil(points[i]));
                return y0 + (int)((long)(y1 - y0) * (parameter - x0) / Math.Max(1, x1 - x0));
            }
        }
        return permil(points[^1]);
    }

    private static int VoteReward(ProduceRun run, UserProduceProgressAudition row)
    {
        var difficulty = Difficulty(run, run.Progress.StepType, run.Progress.StepSelectNumber);
        if (difficulty is null || difficulty.VoteCount <= 0 || difficulty.BaseScore <= 0)
        {
            return 0;
        }
        var fraction = Math.Min(750L, 510L * row.Score / difficulty.BaseScore);
        return (int)(difficulty.VoteCount * fraction / 1000);
    }

    private static string Letter(ProduceRun run, ProduceStepType type) => FirstStar.Is(run) ? (type == ProduceStepType.AuditionFinal ? "final" : "mid") : Letter(type);

    private static string Letter(ProduceStepType type) => type switch
    {
        ProduceStepType.AuditionMid1 => "a",
        ProduceStepType.AuditionMid2 => "b",
        _ => "final",
    };

    private static ProducePhaseType StartPhase(ProduceStepType type) => type switch
    {
        ProduceStepType.AuditionMid1 => ProducePhaseType.StartAuditionMid1,
        ProduceStepType.AuditionMid2 => ProducePhaseType.StartAuditionMid2,
        _ => ProducePhaseType.StartAuditionFinal,
    };

    private static ProducePhaseType EndPhase(ProduceStepType type) => type switch
    {
        ProduceStepType.AuditionMid1 => ProducePhaseType.EndAuditionMid1,
        ProduceStepType.AuditionMid2 => ProducePhaseType.EndAuditionMid2,
        _ => ProducePhaseType.EndAuditionFinal,
    };
}
