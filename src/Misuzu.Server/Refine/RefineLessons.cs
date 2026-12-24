using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.State;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Refine;

public static class RefineLessons
{
    private const int LimitTurn = 10;
    private const int PerfectGrowthPermil = 1000;
    private const int RewardProducePoint = 100;
    private const int MaxTurnReroll = 2;

    private static readonly (int Success, int Perfect)[] Levels =
    [
        (100, 200), (200, 600), (600, 1900), (1900, 6000), (6000, 19000),
        (19000, 60000), (60000, 190000), (190000, 600000), (600000, 1900000), (1900000, 6000000),
    ];

    public static bool IsLesson(RefineStepType type) => type is RefineStepType.LessonVocal or RefineStepType.LessonDance or RefineStepType.LessonVisual;

    public static void SetThresholds(UserRefineProgressSectionStep row, IReadOnlyCollection<RefineStepType> selected)
    {
        (int Success, int Perfect, int Growth) Level(RefineStepType type)
        {
            var (success, perfect) = Levels[Math.Min(Levels.Length - 1, selected.Count(s => s == type))];
            return (success, perfect, 1000 * success / perfect);
        }
        (row.VocalLessonSuccessThreshold, row.VocalLessonPerfectThreshold, row.VocalLessonGrowthPermil) = Level(RefineStepType.LessonVocal);
        (row.DanceLessonSuccessThreshold, row.DanceLessonPerfectThreshold, row.DanceLessonGrowthPermil) = Level(RefineStepType.LessonDance);
        (row.VisualLessonSuccessThreshold, row.VisualLessonPerfectThreshold, row.VisualLessonGrowthPermil) = Level(RefineStepType.LessonVisual);
        row.VocalLessonPerfectGrowthPermil = row.DanceLessonPerfectGrowthPermil = row.VisualLessonPerfectGrowthPermil = PerfectGrowthPermil;
    }

    public static void Start(RefineRun run)
    {
        run.Require(RefineProgressStatusType.SectionStepStart);
        run.Require(RefineStepLessonStatusType.Start);
        var row = run.Step;
        var (success, perfect) = row.SelectedStepType switch
        {
            RefineStepType.LessonVocal => (row.VocalLessonSuccessThreshold, row.VocalLessonPerfectThreshold),
            RefineStepType.LessonDance => (row.DanceLessonSuccessThreshold, row.DanceLessonPerfectThreshold),
            _ => (row.VisualLessonSuccessThreshold, row.VisualLessonPerfectThreshold),
        };
        row.RefineLesson = new RefineLesson { StepType = row.SelectedStepType, LimitTurn = LimitTurn, SuccessThreshold = success, PerfectThreshold = perfect, Seed = run.Seed() };
        row.RefineLessonResult = null;
        run.Transaction.Put(row);
        RefineExamMissions.Create(run, true);
        run.Progress.StatusType = RefineProgressStatusType.SectionStepEnd;
        run.Progress.LessonStatusType = RefineStepLessonStatusType.ExamEnd;
    }

    public static void ExamEnd(RefineRun run, RefineStepLessonExamEndRequest request)
    {
        run.Require(RefineStepLessonStatusType.ExamEnd);
        if (request.Result is not { Score: >= 0, Stamina: >= 0, RemainingTurn: >= 0 } result)
        {
            throw GameErrorException.Invalid("refine lesson end without a valid result");
        }
        CheckDrinks(run, result.ProduceDrinkIds);
        var row = run.Step;
        row.RefineLessonResult = result.Clone();
        run.Transaction.Put(row);
        RefineExamMissions.Report(run, request.ExamMissionResults.Select(m => (m.Number, m.ResultTriggerCount)));
        CountCommands(run, request.TurnEndLogs);
        run.Progress.LessonStatusType = RefineStepLessonStatusType.ExamResult;
    }

    public static void Continue(RefineRun run)
    {
        run.Require(RefineStepLessonStatusType.ExamResult);
        if (run.Progress.LessonContinueCount >= run.Setting.LessonContinueCount)
        {
            throw GameErrorException.Invalid("no refine lesson retry left");
        }
        Inventory.Consume(run.Transaction, run.Master.All<Master.Setting>().First().ProduceContinueItemID, 1);
        var row = run.Step;
        row.RefineLesson.Seed = run.Seed();
        row.RefineLessonResult = null;
        run.Transaction.Put(row);
        RefineExamMissions.ClearCounts(run);
        run.Progress.LessonContinueCount++;
        run.Progress.LessonStatusType = RefineStepLessonStatusType.ExamEnd;
    }

    public static RefineStepLessonExamResultResponse ExamResult(RefineRun run, IReadOnlyList<int> missionNumbers)
    {
        run.Require(RefineStepLessonStatusType.ExamResult);
        var p = run.Progress;
        var row = run.Step;
        var (lesson, result) = (row.RefineLesson, row.RefineLessonResult);
        var response = new RefineStepLessonExamResultResponse();
        var missions = RefineExamMissions.Achieved(run, missionNumbers);
        p.Stamina = Math.Min(p.MaxStamina, result.Stamina);
        p.ProduceDrinkIds.Clear();
        p.ProduceDrinkIds.AddRange(result.ProduceDrinkIds);
        p.LessonStatusType = RefineStepLessonStatusType.End;
        if (result.Score < lesson.SuccessThreshold)
        {
            p.IsFailed = true;
            return response;
        }
        var growth = result.Score >= lesson.PerfectThreshold ? PerfectGrowthPermil : (int)(1000L * result.Score / lesson.PerfectThreshold);
        response.LessonGrowthParameter = new RefineStepLessonExamResultResponse.Types.LessonGrowthParameter { BeforeVocalPermil = p.VocalPermil, BeforeDancePermil = p.DancePermil, BeforeVisualPermil = p.VisualPermil };
        switch (lesson.StepType)
        {
            case RefineStepType.LessonVocal: p.VocalPermil += growth; break;
            case RefineStepType.LessonDance: p.DancePermil += growth; break;
            default: p.VisualPermil += growth; break;
        }
        response.LessonGrowthParameter.AfterVocalPermil = p.VocalPermil;
        response.LessonGrowthParameter.AfterDancePermil = p.DancePermil;
        response.LessonGrowthParameter.AfterVisualPermil = p.VisualPermil;
        p.ProducePoint += RewardProducePoint;
        response.LessonRewardResults.Add(new ProduceRewardResult { ResourceType = ProduceResourceType.ProducePoint, Quantity = RewardProducePoint });
        var turnReroll = Math.Min(result.RemainingTurn, MaxTurnReroll);
        if (turnReroll > 0)
        {
            response.TurnRewardResults.Add(Reroll(run, turnReroll));
        }
        response.ExamMissionRewardResults.AddRange(missions.Select(q => Reroll(run, q)));
        run.Queue(RefineActionType.SelectPresentGroup, RefinePresents.LessonAction);
        return response;
    }

    public static void End(RefineRun run)
    {
        run.Require(RefineStepLessonStatusType.End);
        run.RequireNoAction();
        var p = run.Progress;
        var row = run.Step;
        row.RefineLesson = null;
        row.RefineLessonResult = null;
        run.Transaction.Put(row);
        run.DeleteRows<UserRefineProgressExamMission>();
        p.LessonStatusType = RefineStepLessonStatusType.Unknown;
        if (p.IsFailed)
        {
            p.StatusType = RefineProgressStatusType.Result;
            return;
        }
        RefineEffects.FireLessonItems(run);
        p.StatusType = RefineProgressStatusType.SectionStepSelect;
        p.SectionStepNumber++;
    }

    public static ProduceRewardResult Reroll(RefineRun run, int quantity)
    {
        run.Progress.RemainingRewardRerollCount += quantity;
        return new ProduceRewardResult { ResourceType = ProduceResourceType.RewardReroll, Quantity = quantity };
    }

    public static void CheckDrinks(RefineRun run, IReadOnlyCollection<string> drinkIds)
    {
        if (drinkIds.Count > run.Setting.ProduceDrinkLimitCount || drinkIds.Any(id => run.Master.Find<Master.ProduceDrink>(id) is null))
        {
            throw GameErrorException.Invalid($"refine drinks [{string.Join(",", drinkIds)}]");
        }
    }

    public static void CountCommands(RefineRun run, IEnumerable<ExamContestTurn> turns)
    {
        var commands = turns.SelectMany(t => t.ExamContestCommands).Select(c => c.CommandType).ToList();
        run.Track(MissionType.IncrementRefineUseProduceCardCount, commands.Count(c => c == ExamCommandType.UseHand));
        run.Track(MissionType.IncrementRefineUseProduceDrinkCount, commands.Count(c => c == ExamCommandType.UseDrink));
    }
}
