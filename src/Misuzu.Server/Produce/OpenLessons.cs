using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public static class OpenLessons
{
    private static readonly ProduceParameterType[] Parameters = [ProduceParameterType.Vocal, ProduceParameterType.Dance, ProduceParameterType.Visual];

    public static (ProduceParameterType Parameter, bool Sp, bool Star)? Kind(ProduceStepType type) => type switch
    {
        ProduceStepType.OpenLessonVocalNormal => (ProduceParameterType.Vocal, false, false),
        ProduceStepType.OpenLessonVocalSp => (ProduceParameterType.Vocal, true, false),
        ProduceStepType.OpenLessonVocalNormalStar => (ProduceParameterType.Vocal, false, true),
        ProduceStepType.OpenLessonVocalSpStar => (ProduceParameterType.Vocal, true, true),
        ProduceStepType.OpenLessonDanceNormal => (ProduceParameterType.Dance, false, false),
        ProduceStepType.OpenLessonDanceSp => (ProduceParameterType.Dance, true, false),
        ProduceStepType.OpenLessonDanceNormalStar => (ProduceParameterType.Dance, false, true),
        ProduceStepType.OpenLessonDanceSpStar => (ProduceParameterType.Dance, true, true),
        ProduceStepType.OpenLessonVisualNormal => (ProduceParameterType.Visual, false, false),
        ProduceStepType.OpenLessonVisualSp => (ProduceParameterType.Visual, true, false),
        ProduceStepType.OpenLessonVisualNormalStar => (ProduceParameterType.Visual, false, true),
        ProduceStepType.OpenLessonVisualSpStar => (ProduceParameterType.Visual, true, true),
        _ => null,
    };

    private static ProduceStepType StepType(ProduceParameterType parameter, bool sp, bool star) => (parameter, sp, star) switch
    {
        (ProduceParameterType.Vocal, false, false) => ProduceStepType.OpenLessonVocalNormal,
        (ProduceParameterType.Vocal, true, false) => ProduceStepType.OpenLessonVocalSp,
        (ProduceParameterType.Vocal, false, true) => ProduceStepType.OpenLessonVocalNormalStar,
        (ProduceParameterType.Vocal, true, true) => ProduceStepType.OpenLessonVocalSpStar,
        (ProduceParameterType.Dance, false, false) => ProduceStepType.OpenLessonDanceNormal,
        (ProduceParameterType.Dance, true, false) => ProduceStepType.OpenLessonDanceSp,
        (ProduceParameterType.Dance, false, true) => ProduceStepType.OpenLessonDanceNormalStar,
        (ProduceParameterType.Dance, true, true) => ProduceStepType.OpenLessonDanceSpStar,
        (ProduceParameterType.Visual, false, false) => ProduceStepType.OpenLessonVisualNormal,
        (ProduceParameterType.Visual, true, false) => ProduceStepType.OpenLessonVisualSp,
        (ProduceParameterType.Visual, false, true) => ProduceStepType.OpenLessonVisualNormalStar,
        _ => ProduceStepType.OpenLessonVisualSpStar,
    };

    public static void Schedule(ProduceRun run, UserProduceProgressSchedule row, int period, bool star, int spBasePermil)
    {
        var p = run.Progress;
        var master = run.Master.Find<Master.Produce>(p.ProduceId);
        var produce = ProduceLayouts.SharedContentId(master is { ProduceSplitType: ProduceSplitType.Final } ? master.SplitPairProduceId : p.ProduceId);
        foreach (var parameter in Parameters)
        {
            var rate = parameter switch
            {
                ProduceParameterType.Vocal => p.LessonVocalSpChangeRatePermil,
                ProduceParameterType.Dance => p.LessonDanceSpChangeRatePermil,
                _ => p.LessonVisualSpChangeRatePermil,
            };
            var sp = run.Chance(spBasePermil + rate);
            var others = Parameters.Where(x => x != parameter).ToArray();
            var sub = others[run.Random.Next(others.Length)];
            var id = $"p_step_open_lesson-{produce}-{period:00}-{(star ? "star" : "parameter")}{(sp ? "-sp" : "")}-sub_{Token(sub)}";
            row.StepTypes.Add(StepType(parameter, sp, star));
            row.StepSubParameterTypes.Add(sub);
            SetId(row, parameter, sp, star, id);
        }
        row.StepTypes.Add(ProduceStepType.Refresh);
        row.StepSubParameterTypes.Add(ProduceParameterType.Unknown);
    }

    public static string LessonId(UserProduceProgressSchedule schedule, ProduceStepType type)
    {
        if (Kind(type) is not { } kind)
        {
            return "";
        }
        return (kind.Parameter, kind.Sp, kind.Star) switch
        {
            (ProduceParameterType.Vocal, false, false) => schedule.VocalProduceStepOpenLessonId,
            (ProduceParameterType.Vocal, true, false) => schedule.VocalSpProduceStepOpenLessonId,
            (ProduceParameterType.Vocal, false, true) => schedule.VocalStarProduceStepOpenLessonId,
            (ProduceParameterType.Vocal, true, true) => schedule.VocalSpStarProduceStepOpenLessonId,
            (ProduceParameterType.Dance, false, false) => schedule.DanceProduceStepOpenLessonId,
            (ProduceParameterType.Dance, true, false) => schedule.DanceSpProduceStepOpenLessonId,
            (ProduceParameterType.Dance, false, true) => schedule.DanceStarProduceStepOpenLessonId,
            (ProduceParameterType.Dance, true, true) => schedule.DanceSpStarProduceStepOpenLessonId,
            (ProduceParameterType.Visual, false, false) => schedule.VisualProduceStepOpenLessonId,
            (ProduceParameterType.Visual, true, false) => schedule.VisualSpProduceStepOpenLessonId,
            (ProduceParameterType.Visual, false, true) => schedule.VisualStarProduceStepOpenLessonId,
            _ => schedule.VisualSpStarProduceStepOpenLessonId,
        };
    }

    public static (int Before, int After) Start(ProduceRun run)
    {
        var p = run.Progress;
        var kind = Kind(p.StepType) ?? throw GameErrorException.Invalid($"open lesson start during {p.StepType}");
        if (p.InProgressStep && p.HasInterruptedBefore)
        {
            return (p.Stamina, p.Stamina);
        }
        if (p.InProgressStep)
        {
            throw GameErrorException.Invalid("the lesson already started");
        }
        var lesson = Lesson(run);
        SkillEngine.Fire(run, new TriggerContext(ProducePhaseType.StartLesson, kind.Parameter, kind.Sp ? "sp" : "normal"), run.Logger);
        var before = p.Stamina;
        run.ChangeStamina(-lesson.Stamina);
        p.InProgressStep = true;
        return (before, p.Stamina);
    }

    public static List<ProduceRewardResult> End(ProduceRun run)
    {
        var p = run.Progress;
        var kind = Kind(p.StepType) ?? throw GameErrorException.Invalid($"open lesson end during {p.StepType}");
        if (!p.InProgressStep)
        {
            throw GameErrorException.Invalid("the lesson has not started");
        }
        var lesson = Lesson(run);
        var growth = new ProduceLessonGrowthResult();
        foreach (var parameter in Parameters)
        {
            var amount = parameter == kind.Parameter ? lesson.MainParameter : parameter == lesson.SubParameterType ? lesson.SubParameter : 0;
            if (amount <= 0)
            {
                continue;
            }
            var bonus = amount * run.GrowthRate(parameter) / 1000;
            var applied = run.AddParameter(parameter, amount + bonus);
            var (gain, fitted, _) = ProduceRun.FitGrowth(amount, bonus, 0, applied);
            switch (parameter)
            {
                case ProduceParameterType.Vocal: growth.Vocal = gain; growth.GrowthRateBonusVocal = fitted; break;
                case ProduceParameterType.Dance: growth.Dance = gain; growth.GrowthRateBonusDance = fitted; break;
                default: growth.Visual = gain; growth.GrowthRateBonusVisual = fitted; break;
            }
        }
        p.LessonGrowthResult = growth;
        var points = ProducePoint(run);
        p.ProducePoint += points;
        var stars = lesson.Star * (1000 + p.StarPermil) / 1000;
        p.Star += stars;
        p.InProgressStep = false;
        SkillEngine.Fire(run, new TriggerContext(ProducePhaseType.EndLesson, kind.Parameter, kind.Sp ? "sp" : "normal"), run.Logger);
        return
        [
            new ProduceRewardResult { ResourceType = ProduceResourceType.ProducePoint, Quantity = points },
            new ProduceRewardResult { ResourceType = ProduceResourceType.Star, Quantity = stars },
        ];
    }

    private static int ProducePoint(ProduceRun run) => run.Progress.ProduceId == "produce-008" ? 50 : 30;

    private static Master.ProduceStepOpenLesson Lesson(ProduceRun run)
    {
        return run.Master.All<Master.ProduceStepOpenLesson>().FirstOrDefault(l => l.Id == run.Progress.StepId)
            ?? throw GameErrorException.Invalid($"open lesson {run.Progress.StepId} is not in the master data");
    }

    private static string Token(ProduceParameterType parameter) => parameter switch
    {
        ProduceParameterType.Vocal => "vo",
        ProduceParameterType.Dance => "da",
        _ => "vi",
    };

    private static void SetId(UserProduceProgressSchedule row, ProduceParameterType parameter, bool sp, bool star, string id)
    {
        switch (parameter, sp, star)
        {
            case (ProduceParameterType.Vocal, false, false): row.VocalProduceStepOpenLessonId = id; break;
            case (ProduceParameterType.Vocal, true, false): row.VocalSpProduceStepOpenLessonId = id; break;
            case (ProduceParameterType.Vocal, false, true): row.VocalStarProduceStepOpenLessonId = id; break;
            case (ProduceParameterType.Vocal, true, true): row.VocalSpStarProduceStepOpenLessonId = id; break;
            case (ProduceParameterType.Dance, false, false): row.DanceProduceStepOpenLessonId = id; break;
            case (ProduceParameterType.Dance, true, false): row.DanceSpProduceStepOpenLessonId = id; break;
            case (ProduceParameterType.Dance, false, true): row.DanceStarProduceStepOpenLessonId = id; break;
            case (ProduceParameterType.Dance, true, true): row.DanceSpStarProduceStepOpenLessonId = id; break;
            case (ProduceParameterType.Visual, false, false): row.VisualProduceStepOpenLessonId = id; break;
            case (ProduceParameterType.Visual, true, false): row.VisualSpProduceStepOpenLessonId = id; break;
            case (ProduceParameterType.Visual, false, true): row.VisualStarProduceStepOpenLessonId = id; break;
            default: row.VisualSpStarProduceStepOpenLessonId = id; break;
        }
    }
}
