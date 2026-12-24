using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.State;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Refine;

public static class RefineAuditions
{
    public static void Start(RefineRun run)
    {
        run.Require(RefineProgressStatusType.SectionStepStart);
        run.Require(RefineStepAuditionStatusType.Start);
        var row = run.Step;
        RefineExamMissions.Create(run, false);
        row.AuditionExamContestSituation = Situation(run, row);
        row.AuditionExamBattleResult = null;
        run.Transaction.Put(row);
        run.Progress.StatusType = RefineProgressStatusType.SectionStepEnd;
        run.Progress.AuditionStatusType = RefineStepAuditionStatusType.ExamEnd;
    }

    public static void ExamEnd(RefineRun run, RefineStepAuditionExamEndRequest request)
    {
        run.Require(RefineStepAuditionStatusType.ExamEnd);
        if (request.Result is not { Rank: >= 1, Score: >= 0, Stamina: >= 0 } result)
        {
            throw GameErrorException.Invalid("refine audition end without a valid result");
        }
        RefineLessons.CheckDrinks(run, result.ProduceDrinkIds);
        var row = run.Step;
        row.AuditionExamBattleResult = result.Clone();
        run.Transaction.Put(row);
        RefineExamMissions.Report(run, request.ExamMissionResults.Select(m => (m.Number, m.ResultTriggerCount)));
        RefineLessons.CountCommands(run, request.TurnEndLogs);
        run.Progress.AuditionStatusType = RefineStepAuditionStatusType.ExamResult;
    }

    public static void Continue(RefineRun run)
    {
        run.Require(RefineStepAuditionStatusType.ExamResult);
        var row = run.Step;
        if (row.AuditionExamBattleResult.Rank == 1 || run.Progress.AuditionContinueCount >= run.Setting.AuditionContinueCount)
        {
            throw GameErrorException.Invalid("no refine audition retry left");
        }
        Inventory.Consume(run.Transaction, run.Master.All<Master.Setting>().First().ProduceContinueItemID, 1);
        row.AuditionExamContestSituation.Stages[0].SelfSections[0].Player.Seed = run.Seed();
        row.AuditionExamBattleResult = null;
        run.Transaction.Put(row);
        RefineExamMissions.ClearCounts(run);
        run.Progress.AuditionContinueCount++;
        run.Progress.AuditionStatusType = RefineStepAuditionStatusType.ExamEnd;
    }

    public static RefineStepAuditionExamResultResponse ExamResult(RefineRun run, IReadOnlyList<int> missionNumbers)
    {
        run.Require(RefineStepAuditionStatusType.ExamResult);
        var p = run.Progress;
        var row = run.Step;
        var result = row.AuditionExamBattleResult;
        var response = new RefineStepAuditionExamResultResponse();
        var missions = RefineExamMissions.Achieved(run, missionNumbers);
        p.Stamina = Math.Min(p.MaxStamina, result.Stamina);
        p.ProduceDrinkIds.Clear();
        p.ProduceDrinkIds.AddRange(result.ProduceDrinkIds);
        p.AuditionStatusType = RefineStepAuditionStatusType.End;
        row.AuditionRank = result.Rank;
        row.AuditionScore = result.Score;
        var player = row.AuditionExamContestSituation.Stages[0].SelfSections[0].Player;
        player.ExamActions.Clear();
        player.ExamActions.AddRange(result.ExamActions);
        run.Transaction.Put(row);
        if (!Passed(run, row, result.Rank))
        {
            p.IsFailed = true;
            return response;
        }
        response.RewardResults.AddRange(missions.Select(q => RefineLessons.Reroll(run, q)));
        if (run.IsLastSection)
        {
            return response;
        }
        for (var i = 0; i < RefinePresents.ParkCount(p.SectionNumber); i++)
        {
            run.Queue(RefineActionType.SelectPresent, RefinePresents.ParkAction);
        }
        if (run.SubCards.Count > 0)
        {
            run.Queue(RefineActionType.SwapSubProduceCard);
        }
        return response;
    }

    public static void End(RefineRun run)
    {
        run.Require(RefineStepAuditionStatusType.End);
        run.RequireNoAction();
        var p = run.Progress;
        var row = run.Step;
        row.AuditionExamBattleResult = null;
        run.Transaction.Put(row);
        run.DeleteRows<UserRefineProgressExamMission>();
        p.AuditionStatusType = RefineStepAuditionStatusType.Unknown;
        if (p.IsFailed)
        {
            p.StatusType = RefineProgressStatusType.Result;
            return;
        }
        run.Track(MissionType.IncrementRefineClearSectionCount, 1);
        if (run.IsLastSection)
        {
            p.StatusType = RefineProgressStatusType.Result;
            return;
        }
        p.StatusType = RefineProgressStatusType.SectionStepSelect;
        p.SectionNumber++;
        p.SectionStepNumber = 1;
    }

    public static bool Passed(MasterStore master, UserRefineProgressSectionStep row, int rank)
    {
        return rank >= 1 && rank <= (master.Find<Master.RefineStepAudition>(row.RefineStepAuditionId)?.RankThreshold ?? 1);
    }

    private static bool Passed(RefineRun run, UserRefineProgressSectionStep row, int rank) => Passed(run.Master, row, rank);

    private static ExamContestSituation Situation(RefineRun run, UserRefineProgressSectionStep row)
    {
        var p = run.Progress;
        var audition = run.Master.Get<Master.RefineStepAudition>(row.RefineStepAuditionId);
        var config = run.Master.Get<Master.ProduceExamBattleConfig>(audition.ProduceExamBattleConfigId);
        var player = new ExamContestPlayer
        {
            Seed = run.Seed(),
            CharacterId = p.CharacterId,
            IdolCardId = p.IdolCardId,
            ExamEffectType = run.Master.Get<Master.IdolCard>(p.IdolCardId).ExamEffectType,
            IdolCardLevelLimitRank = p.IdolCardLevelLimitRank,
            IdolCardPotentialRank = p.IdolCardPotentialRank,
            IsPrimaStella = p.IsPrimaStella,
            IdolCardSkinId = p.IdolCardSkinId,
            VocalBonusPermil = p.VocalPermil,
            DanceBonusPermil = p.DancePermil,
            VisualBonusPermil = p.VisualPermil,
            MaxStamina = p.MaxStamina,
            Stamina = p.Stamina,
        };
        player.ProduceCards.AddRange(run.Deck().Select(RefineRun.Card));
        player.ProduceItems.AddRange(p.ProduceItems.Select(i => new ProduceItem { ProduceItemId = i.ProduceItemId }));
        player.ProduceDrinkIds.AddRange(p.ProduceDrinkIds);
        var stage = new ExamContestStage { PlanType = run.Season.PlanType, ProduceExamGimmickEffectGroupId = audition.ProduceExamGimmickEffectGroupId, ProduceExamBattleNpcGroupId = audition.ProduceExamBattleNpcGroupId };
        stage.StageProduceItems.AddRange(audition.ProduceItemIds.Select(id => new ProduceItem { ProduceItemId = id }));
        stage.ExcludeProduceCardIds.AddRange(p.RefineExcludeProduceCardIds);
        stage.SelfSections.Add(new ExamContestSection { LimitTurn = config.Turn, Player = player });
        stage.ExamMissions.AddRange(run.Transaction.All<UserRefineProgressExamMission>().OrderBy(m => m.Number).Select(m => new ExamMission
        {
            ProduceExamTriggerId = m.ProduceExamTriggerId,
            ThresholdTriggerCount = m.ThresholdTriggerCount,
            IconAssetId = m.IconAssetId,
            BackgroundColor = m.BackgroundColor,
            ResourceType = m.ResourceType,
            ResourceId = m.ResourceId,
            Quantity = m.Quantity,
        }));
        var situation = new ExamContestSituation
        {
            AppVersion = run.Seasons.AppVersion,
            MasterVersion = run.Seasons.MasterVersion,
            MasterHash = run.Master.Version,
            IsStaticTurnParameterType = config.IsStaticTurnParameterType,
            Vocal = config.Vocal,
            Dance = config.Dance,
            Visual = config.Visual,
            ExamSettingId = run.Setting.ExamSettingID,
        };
        situation.Stages.Add(stage);
        return situation;
    }
}
