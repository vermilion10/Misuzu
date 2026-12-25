using System.Text;
using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public static class LegendLessons
{
    private const int RewardProducePoint = 80;
    private const int CardChoiceCount = 3;
    private const int CardUpgradePermil = 300;
    private const int FullClearHardBonus = 30;
    private const int HardBonusDivisor = 3;

    public static (ProduceParameterType Parameter, bool Sp)? Kind(ProduceStepType type) => type switch
    {
        ProduceStepType.LegendLessonVocalNormal => (ProduceParameterType.Vocal, false),
        ProduceStepType.LegendLessonVocalSp => (ProduceParameterType.Vocal, true),
        ProduceStepType.LegendLessonDanceNormal => (ProduceParameterType.Dance, false),
        ProduceStepType.LegendLessonDanceSp => (ProduceParameterType.Dance, true),
        ProduceStepType.LegendLessonVisualNormal => (ProduceParameterType.Visual, false),
        ProduceStepType.LegendLessonVisualSp => (ProduceParameterType.Visual, true),
        _ => null,
    };

    public static void Schedule(ProduceRun run, UserProduceProgressSchedule row, int number, int spBasePermil)
    {
        var p = run.Progress;
        var family = Family(run);
        string Id(bool sp) => $"p_step_lesson-{ProduceLayouts.SharedContentId(p.ProduceId)}-{family}-{(sp ? "sp" : "normal")}-{number:00}";
        var vocalSp = run.Chance(spBasePermil + p.LessonVocalSpChangeRatePermil);
        var danceSp = run.Chance(spBasePermil + p.LessonDanceSpChangeRatePermil);
        var visualSp = run.Chance(spBasePermil + p.LessonVisualSpChangeRatePermil);
        row.StepTypes.Add(vocalSp ? ProduceStepType.LegendLessonVocalSp : ProduceStepType.LegendLessonVocalNormal);
        row.StepTypes.Add(danceSp ? ProduceStepType.LegendLessonDanceSp : ProduceStepType.LegendLessonDanceNormal);
        row.StepTypes.Add(visualSp ? ProduceStepType.LegendLessonVisualSp : ProduceStepType.LegendLessonVisualNormal);
        if (vocalSp) row.LegendVocalSpProduceStepLessonId = Id(true); else row.LegendVocalProduceStepLessonId = Id(false);
        if (danceSp) row.LegendDanceSpProduceStepLessonId = Id(true); else row.LegendDanceProduceStepLessonId = Id(false);
        if (visualSp) row.LegendVisualSpProduceStepLessonId = Id(true); else row.LegendVisualProduceStepLessonId = Id(false);
    }

    public static string LessonId(UserProduceProgressSchedule schedule, ProduceStepType type) => type switch
    {
        ProduceStepType.LegendLessonVocalNormal => schedule.LegendVocalProduceStepLessonId,
        ProduceStepType.LegendLessonVocalSp => schedule.LegendVocalSpProduceStepLessonId,
        ProduceStepType.LegendLessonDanceNormal => schedule.LegendDanceProduceStepLessonId,
        ProduceStepType.LegendLessonDanceSp => schedule.LegendDanceSpProduceStepLessonId,
        ProduceStepType.LegendLessonVisualNormal => schedule.LegendVisualProduceStepLessonId,
        ProduceStepType.LegendLessonVisualSp => schedule.LegendVisualSpProduceStepLessonId,
        _ => "",
    };

    public static void Start(ProduceRun run)
    {
        var p = run.Progress;
        var kind = Kind(p.StepType) ?? throw GameErrorException.Invalid($"lesson start during {p.StepType}");
        if (p.InProgressStep && p.HasInterruptedBefore)
        {
            p.ExamSeedValue = run.Random.Next(1, int.MaxValue);
            return;
        }
        if (p.InProgressStep)
        {
            throw GameErrorException.Invalid("the lesson already started");
        }
        SkillEngine.Fire(run, new TriggerContext(ProducePhaseType.StartLesson, kind.Parameter, kind.Sp ? "sp" : "normal"), run.Logger);
        p.InProgressStep = true;
        p.ExamEndResult = new ProduceExamEndResult();
        p.LessonGrowthResult = new ProduceLessonGrowthResult();
        p.ExamSeedValue = run.Random.Next(1, int.MaxValue);
    }

    public static void End(ProduceRun run, ProduceExamEndResult result)
    {
        var p = run.Progress;
        var kind = Kind(p.StepType) ?? throw GameErrorException.Invalid($"lesson end during {p.StepType}");
        if (!p.InProgressStep)
        {
            throw GameErrorException.Invalid("the lesson has not started");
        }
        if (p.ExamEndResult.StepType == p.StepType && p.ExamEndResult.SuccessThreshold > 0)
        {
            return;
        }
        var level = Level(run);
        var threshold = Math.Min(level?.SuccessThreshold ?? result.SuccessThreshold, Math.Max(0, Room(run, kind.Parameter)));
        var limit = Math.Max(threshold, level?.ResultTargetValueLimit ?? threshold);
        var score = Math.Max(0, result.ResultTargetValue);
        var success = score >= threshold;
        var gain = success ? threshold : score;
        var hard = 0;
        if (kind.Sp && success)
        {
            hard = (Math.Min(score, limit) - threshold) / HardBonusDivisor + (score >= limit ? FullClearHardBonus : 0);
        }

        var growth = new ProduceLessonGrowthResult();
        foreach (var parameter in new[] { ProduceParameterType.Vocal, ProduceParameterType.Dance, ProduceParameterType.Visual })
        {
            var main = parameter == kind.Parameter ? gain : 0;
            var bonus = (main + hard) * run.GrowthRate(parameter) / 1000;
            var applied = run.AddParameter(parameter, main + hard + bonus);
            var (fitMain, fitBonus, fitHard) = ProduceRun.FitGrowth(main, bonus, hard, applied);
            switch (parameter)
            {
                case ProduceParameterType.Vocal:
                    growth.Vocal = fitMain; growth.HardBonusVocal = fitHard; growth.GrowthRateBonusVocal = fitBonus;
                    break;
                case ProduceParameterType.Dance:
                    growth.Dance = fitMain; growth.HardBonusDance = fitHard; growth.GrowthRateBonusDance = fitBonus;
                    break;
                default:
                    growth.Visual = fitMain; growth.HardBonusVisual = fitHard; growth.GrowthRateBonusVisual = fitBonus;
                    break;
            }
        }
        p.LessonGrowthResult = growth;

        p.Stamina = Math.Clamp(result.Stamina, 0, p.MaxStamina);
        p.ProduceDrinkIds.Clear();
        p.ProduceDrinkIds.AddRange(result.ProduceDrinkIds);
        p.ExamEndResult = new ProduceExamEndResult
        {
            StepType = p.StepType,
            ProducePoint = p.ProducePoint,
            Stamina = p.Stamina,
            MaxStamina = p.MaxStamina,
            ResultTargetValue = score,
            SuccessThreshold = threshold,
            ResultTargetValueLimit = score,
        };
        p.ExamSeedValue = 0;

        var schedule = run.Transaction.All<UserProduceProgressSchedule>().FirstOrDefault(s => s.StepNumber == p.StepNumber);
        if (schedule is not null)
        {
            schedule.ExamResultType = success ? ProduceExamResultType.Success : ProduceExamResultType.Failed;
            run.Transaction.Put(schedule);
        }
        OfferRewards(run);
        p.ExamResultType = success ? ProduceExamResultType.Success : ProduceExamResultType.Failed;
        p.EffectStepType = ProduceStepType.Present;
        p.EffectStepId = $"exam_result-{ProduceLayouts.SharedContentId(p.ProduceId)}-{Family(run)}-{FirstStar.Phase(run)}";
        p.OriginStepType = p.StepType;
    }

    private static int Room(ProduceRun run, ProduceParameterType parameter)
    {
        var p = run.Progress;
        return parameter switch
        {
            ProduceParameterType.Vocal => run.ParameterLimit + p.VocalAdditionalLimit - p.Vocal,
            ProduceParameterType.Dance => run.ParameterLimit + p.DanceAdditionalLimit - p.Dance,
            _ => run.ParameterLimit + p.VisualAdditionalLimit - p.Visual,
        };
    }

    private static void OfferRewards(ProduceRun run)
    {
        run.Transaction.DeleteAll(Misuzu.Server.State.UserTables.For<UserProduceProgressPresent>());
        Put(run, 1, ProduceDisplayType.Itself, [new UserProduceProgressPresent.Types.Reward { ResourceType = ProduceResourceType.ProducePoint, Quantity = RewardProducePoint }]);
        var drink = RewardPools.RandomDrinks(run, 1).FirstOrDefault();
        var position = 2;
        if (drink is not null)
        {
            Put(run, position++, ProduceDisplayType.Itself, [new UserProduceProgressPresent.Types.Reward { ResourceType = ProduceResourceType.ProduceDrink, ResourceId = drink.ResourceId, Quantity = 1 }]);
        }
        var cards = RewardPools.RandomCards(run, CardChoiceCount, Business.Period(run), CardUpgradePermil)
            .Select(c => new UserProduceProgressPresent.Types.Reward { ResourceType = ProduceResourceType.ProduceCard, ResourceId = c.ResourceId, ResourceLevel = c.ResourceLevel, Quantity = 1 }).ToList();
        if (cards.Count > 0)
        {
            Put(run, position, ProduceDisplayType.Choice, cards);
        }
    }

    private static void Put(ProduceRun run, int position, ProduceDisplayType display, List<UserProduceProgressPresent.Types.Reward> rewards)
    {
        var row = new UserProduceProgressPresent { PositionNumber = position, DisplayType = display, RewardCount = rewards.Count, PickCount = 1 };
        row.Rewards.AddRange(rewards);
        run.Transaction.Put(row);
    }

    private static Master.ProduceStepLessonLevel? Level(ProduceRun run)
    {
        var lesson = run.Master.All<Master.ProduceStepLesson>().FirstOrDefault(l => l.Id == run.Progress.StepId);
        return lesson is null ? null : run.Master.All<Master.ProduceStepLessonLevel>().FirstOrDefault(l => l.Id == lesson.ProduceStepLessonLevelId);
    }

    public static string Family(ProduceRun run)
    {
        var idolCard = run.Master.Get<Master.IdolCard>(run.Progress.IdolCardId);
        var name = idolCard.ExamEffectType.ToString();
        if (name.StartsWith("Exam", StringComparison.Ordinal))
        {
            name = name[4..];
        }
        var builder = new StringBuilder();
        foreach (var c in name)
        {
            if (char.IsUpper(c) && builder.Length > 0)
            {
                builder.Append('_');
            }
            builder.Append(char.ToLowerInvariant(c));
        }
        return builder.ToString();
    }
}
