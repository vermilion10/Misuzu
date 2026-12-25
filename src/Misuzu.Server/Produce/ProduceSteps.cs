using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Google.Protobuf.WellKnownTypes;
using Misuzu.Server.State;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public sealed class ProduceSteps(MasterStore master, Random random, ILogger logger)
{
    private const string SessionTable = "ProduceSession";

    private ProduceRun Load(UserTransaction tx)
    {
        var run = new ProduceRun(tx, master, random) { Logger = logger };
        if (!run.IsActive)
        {
            throw GameErrorException.Invalid("no produce is in progress");
        }
        run.Progress.IsInterrupted = false;
        return run;
    }

    public ProduceReadAdvResponse ReadAdv(UserTransaction tx, ProduceReadAdvRequest request)
    {
        var run = Load(tx);
        if (run.Progress.Status == ProduceProgressStatus.OpeningAdv)
        {
            var opening = EventEngine.OpeningEvent(run);
            if (opening is null)
            {
                logger.LogWarning("No opening event for {Character} in {Produce}", run.Progress.CharacterId, run.Progress.ProduceId);
                run.SelectNextStep();
            }
            else
            {
                EventEngine.Begin(run, opening, ProduceProgressStatus.CharacterEventOpening);
            }
        }
        run.SaveProgress();
        return new ProduceReadAdvResponse();
    }

    public ProduceStepEventResponse StepEvent(UserTransaction tx, ProduceStepEventRequest request)
    {
        var run = Load(tx);
        if (run.Progress.Status == ProduceProgressStatus.StepAction && run.Progress.StepType is ProduceStepType.EventActivity or ProduceStepType.EventSchool or ProduceStepType.EventSchoolVocal or ProduceStepType.EventSchoolDance or ProduceStepType.EventSchoolVisual && run.Progress.EffectStepId.Length == 0 && run.Progress.StepId.Length > 0)
        {
            EventEngine.Begin(run, run.Progress.StepId, ProduceProgressStatus.StepAction, run.Progress.StepType);
        }
        var status = run.Progress.Status;
        var success = EventEngine.Resolve(run, request.SuggestionIndex, logger);
        switch (status)
        {
            case ProduceProgressStatus.CharacterEventOpening:
                SkillEngine.Fire(run, new TriggerContext(ProducePhaseType.EndStepEventCharacterOpening), logger);
                run.SelectNextStep();
                break;
            case ProduceProgressStatus.BeforeStepSupportCardEvent:
            case ProduceProgressStatus.BeforeStepCharacterEvent:
                run.Progress.Status = ProduceProgressStatus.StepAction;
                break;
            case ProduceProgressStatus.CharacterEventFailure:
            case ProduceProgressStatus.CharacterEventEnding:
            case ProduceProgressStatus.IdolCardEvent:
                Ending.AfterEvent(run, status);
                break;
            case ProduceProgressStatus.StepAction:
                EndStep(run);
                break;
            case ProduceProgressStatus.AfterStepAuditionCharacterEvent when run.Progress.StepType == ProduceStepType.AuditionFinal:
                run.Progress.Status = ProduceProgressStatus.StartBeforeLiveEvaluation;
                break;
            case ProduceProgressStatus.AfterStepSupportCardEvent:
            case ProduceProgressStatus.AfterStepIdolCardEvent:
                if (run.Progress.EffectStepId.Length == 0 && !FirstStar.BeginAfterStepStory(run) && !Hif.BeginAfterStepStory(run))
                {
                    run.SelectNextStep();
                }
                break;
            default:
                run.SelectNextStep();
                break;
        }
        run.SaveProgress();
        var response = new ProduceStepEventResponse { Success = success };
        response.EffectResults.AddRange(run.EffectResults);
        return response;
    }

    public ProduceActivateEffectResponse ActivateEffect(UserTransaction tx, ProduceActivateEffectRequest request)
    {
        var run = Load(tx);
        var results = Choices.Activate(run, request.PickIndexes, request.PickIndexes2, logger);
        run.SaveProgress();
        var response = new ProduceActivateEffectResponse();
        response.EffectResults.AddRange(results);
        response.EffectResults.AddRange(run.EffectResults);
        return response;
    }

    public ProduceRerollSelectProduceCardResponse RerollSelectProduceCard(UserTransaction tx, ProduceRerollSelectProduceCardRequest request)
    {
        var run = Load(tx);
        Choices.Reroll(run);
        run.SaveProgress();
        return new ProduceRerollSelectProduceCardResponse();
    }

    public ProduceStepBusinessStartResponse StepBusinessStart(UserTransaction tx, ProduceStepBusinessStartRequest request)
    {
        var run = Load(tx);
        RequireStep(run, ProduceStepType.Business);
        Business.Start(run);
        run.SaveProgress();
        var response = new ProduceStepBusinessStartResponse();
        response.EffectResults.AddRange(run.EffectResults);
        return response;
    }

    public ProduceStepBusinessSelectResponse StepBusinessSelect(UserTransaction tx, ProduceStepBusinessSelectRequest request)
    {
        var run = Load(tx);
        RequireStep(run, ProduceStepType.Business);
        var consumption = Business.Select(run, request.BusinessType);
        run.Progress.InProgressStep = false;
        run.SaveProgress();
        var response = new ProduceStepBusinessSelectResponse();
        response.ConsumptionResults.Add(consumption);
        response.EffectResults.AddRange(run.EffectResults);
        return response;
    }

    public ProduceDiscardDrinkResponse DiscardDrink(UserTransaction tx, ProduceDiscardDrinkRequest request)
    {
        var run = Load(tx);
        foreach (var index in request.DrinkIndexes.Distinct().OrderByDescending(i => i))
        {
            if (index >= 0 && index < run.Progress.ProduceDrinkIds.Count)
            {
                run.Progress.ProduceDrinkIds.RemoveAt(index);
            }
        }
        run.SaveProgress();
        return new ProduceDiscardDrinkResponse();
    }

    public ProduceNextResponse Next(UserTransaction tx, ProduceNextRequest request)
    {
        var run = Load(tx);
        var p = run.Progress;
        if (p.Status != ProduceProgressStatus.SelectNextStep)
        {
            throw GameErrorException.Invalid($"next step while {p.Status}");
        }
        var stepNumber = p.StepNumber + 1;
        var schedule = run.Transaction.All<UserProduceProgressSchedule>().FirstOrDefault(s => s.StepNumber == stepNumber)
            ?? throw GameErrorException.Invalid($"no step {stepNumber}");
        if (request.StepType == ProduceStepType.Unknown ? !MustSkip(run, schedule) : !schedule.StepTypes.Contains(request.StepType))
        {
            throw GameErrorException.Invalid($"{request.StepType} is not offered at step {stepNumber}");
        }
        if (request.StepType == ProduceStepType.Refresh && run.Produce.MaxRefreshCount > 0 && Refreshes(run) >= run.Produce.MaxRefreshCount)
        {
            throw GameErrorException.Invalid("no refreshes left");
        }
        schedule.SelectedStepType = request.StepType;
        if (request.SelectNumber > 0)
        {
            schedule.StepSelectNumber = request.SelectNumber;
        }
        run.Transaction.Put(schedule);
        p.StepNumber = stepNumber;
        p.StepType = request.StepType;
        p.StepId = SelfLesson(request.StepType) is { } lesson ? LessonId(schedule, lesson.Parameter, lesson.Sp)
            : OpenLessons.Kind(request.StepType) is not null ? OpenLessons.LessonId(schedule, request.StepType)
            : LegendLessons.LessonId(schedule, request.StepType);
        p.InProgressStep = false;
        p.Status = ProduceProgressStatus.StepAction;
        p.ExamResultType = ProduceExamResultType.Unknown;
        p.ProduceNavigationNormalNumber = 1;
        if (request.StepType == ProduceStepType.Business)
        {
            Business.Offer(run);
        }
        else if (request.StepType is ProduceStepType.FanPresent or ProduceStepType.Present)
        {
            Present.Prepare(run);
        }
        else if (request.StepType == ProduceStepType.Shop)
        {
            Shop.Prepare(run);
        }
        else if (request.StepType == ProduceStepType.Interval)
        {
            p.StepId = Interval.StepId(run);
        }
        else if (request.StepType == ProduceStepType.Customize)
        {
            p.StepId = "customize";
        }
        else if (request.StepType == ProduceStepType.EventActivity)
        {
            p.StepId = (FirstStar.Is(run) ? FirstStar.StepEvent(run, "activity") : Hif.Is(run) ? Hif.ActivityEvent(run) : ActivityEvent(run)) ?? "";
        }
        else if (request.StepType is ProduceStepType.EventSchoolVocal or ProduceStepType.EventSchoolDance or ProduceStepType.EventSchoolVisual)
        {
            p.StepId = Hif.SchoolEvent(run, request.StepType) ?? "";
        }
        else if (request.StepType == ProduceStepType.EventSchool)
        {
            p.StepId = FirstStar.StepEvent(run, "school") ?? "";
        }
        else if (Audition.IsAudition(request.StepType))
        {
            Audition.Prepare(run, schedule, request.SelectNumber);
            run.Transaction.Put(schedule);
        }
        SkillEngine.Fire(run, new TriggerContext(ProducePhaseType.StartStep), logger);
        if (SupportCardEventStep(request.StepType) && EventEngine.NextSupportCardEvent(run, false) is { } supportEvent)
        {
            EventEngine.Begin(run, supportEvent, ProduceProgressStatus.BeforeStepSupportCardEvent);
        }
        run.SaveProgress();
        var response = new ProduceNextResponse();
        response.EffectResults.AddRange(run.EffectResults);
        return response;
    }

    public ProduceStepSelfLessonStartResponse StepSelfLessonStart(UserTransaction tx, ProduceStepSelfLessonStartRequest request)
    {
        var run = Load(tx);
        var lesson = CurrentSelfLesson(run);
        var before = run.Progress.Stamina;
        if (run.Progress.InProgressStep && run.Progress.HasInterruptedBefore)
        {
            run.SaveProgress();
            return new ProduceStepSelfLessonStartResponse { BeforeStamina = before, AfterStamina = before };
        }
        if (before < lesson.Stamina)
        {
            throw GameErrorException.Invalid($"stamina {before} is below {lesson.Stamina}");
        }
        run.ChangeStamina(-lesson.Stamina);
        run.Progress.InProgressStep = true;
        var kind = SelfLesson(run.Progress.StepType)!.Value;
        SkillEngine.Fire(run, new TriggerContext(ProducePhaseType.StartLesson, kind.Parameter, kind.Sp ? "sp" : "normal"), logger);
        run.SaveProgress();
        var response = new ProduceStepSelfLessonStartResponse { BeforeStamina = before, AfterStamina = run.Progress.Stamina };
        response.EffectResults.AddRange(run.EffectResults);
        return response;
    }

    public ProduceStepSelfLessonEndResponse StepSelfLessonEnd(UserTransaction tx, ProduceStepSelfLessonEndRequest request)
    {
        var run = Load(tx);
        var p = run.Progress;
        var lesson = CurrentSelfLesson(run);
        var kind = SelfLesson(p.StepType)!.Value;
        var bonus = lesson.Parameter * run.GrowthRate(kind.Parameter) / 1000;
        var applied = run.AddParameter(kind.Parameter, lesson.Parameter + bonus);
        var (gain, fitted, _) = ProduceRun.FitGrowth(lesson.Parameter, bonus, 0, applied);
        bonus = fitted;
        var growth = new ProduceLessonGrowthResult();
        switch (kind.Parameter)
        {
            case ProduceParameterType.Vocal:
                growth.Vocal = gain;
                growth.GrowthRateBonusVocal = bonus;
                break;
            case ProduceParameterType.Dance:
                growth.Dance = gain;
                growth.GrowthRateBonusDance = bonus;
                break;
            case ProduceParameterType.Visual:
                growth.Visual = gain;
                growth.GrowthRateBonusVisual = bonus;
                break;
        }
        p.LessonGrowthResult = growth;
        var points = ProduceLayouts.SelfLessonProducePoint(lesson.ProgressLevel);
        p.ProducePoint += points;
        p.InProgressStep = false;
        var gold = RushRun.FinishLesson(run);
        SkillEngine.Fire(run, new TriggerContext(ProducePhaseType.EndLesson, kind.Parameter, kind.Sp ? "sp" : "normal"), logger);
        EndStep(run);
        run.SaveProgress();
        var response = new ProduceStepSelfLessonEndResponse();
        response.RewardResults.Add(new ProduceRewardResult { ResourceType = ProduceResourceType.ProducePoint, Quantity = points });
        if (gold is not null)
        {
            response.RewardResults.Add(gold);
        }
        response.EffectResults.AddRange(run.EffectResults);
        return response;
    }

    public ProduceStepPresentStartResponse StepPresentStart(UserTransaction tx, ProduceStepPresentStartRequest request)
    {
        var run = Load(tx);
        RequirePresentStep(run, false);
        SkillEngine.Fire(run, new TriggerContext(ProducePhaseType.StartPresent), logger);
        Present.Start(run);
        run.SaveProgress();
        var response = new ProduceStepPresentStartResponse();
        response.EffectResults.AddRange(run.EffectResults);
        return response;
    }

    public ProduceStepPresentReceiveResponse StepPresentReceive(UserTransaction tx, ProduceStepPresentReceiveRequest request)
    {
        var run = Load(tx);
        RequirePresentStep(run, true);
        var provided = Present.Receive(run, request.PositionNumber, request.RewardIndexes);
        run.SaveProgress();
        var response = new ProduceStepPresentReceiveResponse();
        response.ProvidedRewards.AddRange(provided);
        response.EffectResults.AddRange(run.EffectResults);
        return response;
    }

    public ProduceStepPresentEndResponse StepPresentEnd(UserTransaction tx, ProduceStepPresentEndRequest request)
    {
        var run = Load(tx);
        RequirePresentStep(run, true);
        ProduceRewardResult? gold = null;
        if (LegendLessons.Kind(run.Progress.StepType) is { } legend)
        {
            gold = RushRun.FinishLesson(run);
            SkillEngine.Fire(run, new TriggerContext(ProducePhaseType.EndLesson, legend.Parameter, legend.Sp ? "sp" : "normal"), logger);
        }
        else
        {
            SkillEngine.Fire(run, new TriggerContext(ProducePhaseType.EndPresent), logger);
        }
        EndStep(run);
        run.SaveProgress();
        var response = new ProduceStepPresentEndResponse();
        if (gold is not null)
        {
            response.RewardResults.Add(gold);
        }
        response.EffectResults.AddRange(run.EffectResults);
        return response;
    }

    public ProduceStepShopStartResponse StepShopStart(UserTransaction tx, ProduceStepShopStartRequest request)
    {
        var run = Load(tx);
        RequireStep(run, ProduceStepType.Shop);
        SkillEngine.Fire(run, new TriggerContext(ProducePhaseType.StartShop), logger);
        Shop.Start(run);
        run.SaveProgress();
        var response = new ProduceStepShopStartResponse();
        response.EffectResults.AddRange(run.EffectResults);
        return response;
    }

    public ProduceStepShopBuyResponse StepShopBuy(UserTransaction tx, ProduceStepShopBuyRequest request)
    {
        var run = Load(tx);
        RequireStep(run, ProduceStepType.Shop);
        var (provided, before, after) = Shop.Buy(run, request.PositionNumber, request.DeckProduceCardIndex);
        SkillEngine.Fire(run, new TriggerContext(ProducePhaseType.BuyShopItem), logger);
        run.SaveProgress();
        var response = new ProduceStepShopBuyResponse { BeforeProducePoint = before, AfterProducePoint = after };
        if (provided is not null)
        {
            response.ProvidedRewards.Add(provided);
        }
        response.EffectResults.AddRange(run.EffectResults);
        return response;
    }

    public ProduceStepShopEndResponse StepShopEnd(UserTransaction tx, ProduceStepShopEndRequest request)
    {
        var run = Load(tx);
        RequireStep(run, ProduceStepType.Shop);
        SkillEngine.Fire(run, new TriggerContext(ProducePhaseType.EndShop), logger);
        Shop.ClearDiscounts(run);
        EndStep(run);
        run.SaveProgress();
        var response = new ProduceStepShopEndResponse();
        response.EffectResults.AddRange(run.EffectResults);
        return response;
    }

    public ProduceStepIntervalStartResponse StepIntervalStart(UserTransaction tx, ProduceStepIntervalStartRequest request)
    {
        var run = Load(tx);
        RequireStep(run, ProduceStepType.Interval);
        SkillEngine.Fire(run, new TriggerContext(ProducePhaseType.StartShop), logger);
        Interval.Start(run);
        run.SaveProgress();
        var response = new ProduceStepIntervalStartResponse();
        response.EffectResults.AddRange(run.EffectResults);
        return response;
    }

    public ProduceStepIntervalRerollResponse StepIntervalReroll(UserTransaction tx, ProduceStepIntervalRerollRequest request)
    {
        var run = Load(tx);
        RequireStep(run, ProduceStepType.Interval);
        Interval.Reroll(run);
        run.SaveProgress();
        return new ProduceStepIntervalRerollResponse();
    }

    public ProduceStepIntervalBuyResponse StepIntervalBuy(UserTransaction tx, ProduceStepIntervalBuyRequest request)
    {
        var run = Load(tx);
        RequireStep(run, ProduceStepType.Interval);
        var (provided, beforePoint, afterPoint, beforeStamina, afterStamina) = Interval.Buy(run, request.PositionNumber, request.Number, request.ProduceCardCustomizeId);
        run.SaveProgress();
        var response = new ProduceStepIntervalBuyResponse { BeforeProducePoint = beforePoint, AfterProducePoint = afterPoint, BeforeStamina = beforeStamina, AfterStamina = afterStamina };
        if (provided is not null)
        {
            response.ProvidedRewards.Add(provided);
        }
        response.EffectResults.AddRange(run.EffectResults);
        return response;
    }

    public ProduceStepIntervalEndResponse StepIntervalEnd(UserTransaction tx, ProduceStepIntervalEndRequest request)
    {
        var run = Load(tx);
        RequireStep(run, ProduceStepType.Interval);
        Interval.End(run);
        EndStep(run);
        run.SaveProgress();
        var response = new ProduceStepIntervalEndResponse();
        response.EffectResults.AddRange(run.EffectResults);
        return response;
    }

    public ProduceStepCustomizeStartResponse StepCustomizeStart(UserTransaction tx, ProduceStepCustomizeStartRequest request)
    {
        var run = Load(tx);
        RequireStep(run, ProduceStepType.Customize);
        SkillEngine.Fire(run, new TriggerContext(ProducePhaseType.StartCustomize), logger);
        Customize.Start(run);
        run.SaveProgress();
        var response = new ProduceStepCustomizeStartResponse();
        response.EffectResults.AddRange(run.EffectResults);
        return response;
    }

    public ProduceStepCustomizeSelectResponse StepCustomizeSelect(UserTransaction tx, ProduceStepCustomizeSelectRequest request)
    {
        var run = Load(tx);
        RequireStep(run, ProduceStepType.Customize);
        var (before, after) = Customize.Select(run, request.DeckProduceCardIndex, request.ProduceCardCustomizeId);
        run.SaveProgress();
        var response = new ProduceStepCustomizeSelectResponse { BeforeProducePoint = before, AfterProducePoint = after };
        response.EffectResults.AddRange(run.EffectResults);
        return response;
    }

    public ProduceStepCustomizeEndResponse StepCustomizeEnd(UserTransaction tx, ProduceStepCustomizeEndRequest request)
    {
        var run = Load(tx);
        RequireStep(run, ProduceStepType.Customize);
        EndStep(run);
        run.SaveProgress();
        var response = new ProduceStepCustomizeEndResponse();
        response.EffectResults.AddRange(run.EffectResults);
        return response;
    }

    public ProduceStepAuditionRefreshResponse StepAuditionRefresh(UserTransaction tx, ProduceStepAuditionRefreshRequest request)
    {
        var run = Load(tx);
        if (run.Progress.Status != ProduceProgressStatus.BeforeAuditionRefresh)
        {
            throw GameErrorException.Invalid($"audition refresh while {run.Progress.Status}");
        }
        var (before, after) = Audition.Refresh(run);
        run.SaveProgress();
        var response = new ProduceStepAuditionRefreshResponse { BeforeStamina = before, AfterStamina = after };
        response.EffectResults.AddRange(run.EffectResults);
        return response;
    }

    public ProduceStepAuditionStartResponse StepAuditionStart(UserTransaction tx, ProduceStepAuditionStartRequest request)
    {
        var run = Load(tx);
        RequireAudition(run);
        Audition.Start(run);
        SupportUpgrades.Apply(run);
        ExamReplays.Begin(run);
        run.SaveProgress();
        var response = new ProduceStepAuditionStartResponse();
        response.EffectResults.AddRange(run.EffectResults);
        return response;
    }

    public ProduceStepAuditionEndExamBattleResponse StepAuditionEndExamBattle(UserTransaction tx, ProduceStepAuditionEndExamBattleRequest request)
    {
        var run = Load(tx);
        RequireAudition(run);
        Audition.EndExamBattle(run, request.Result ?? new ExamBattleResult(), request.NpcResults.Select(n => (n.Number, n.Score)));
        run.SaveProgress();
        return new ProduceStepAuditionEndExamBattleResponse();
    }

    public ProduceContinueResponse Continue(UserTransaction tx, ProduceContinueRequest request)
    {
        var run = Load(tx);
        RequireAudition(run);
        Audition.Continue(run, request.AuditionStepSelectNumber);
        run.SaveProgress();
        return new ProduceContinueResponse();
    }

    public ProduceStepAuditionEndResponse StepAuditionEnd(UserTransaction tx, ProduceStepAuditionEndRequest request)
    {
        var run = Load(tx);
        RequireAudition(run);
        var (rewards, memoryRewards) = Audition.End(run);
        run.SaveProgress();
        var response = new ProduceStepAuditionEndResponse();
        response.RewardResults.AddRange(rewards);
        response.MemoryRewardResults.AddRange(memoryRewards);
        response.EffectResults.AddRange(run.EffectResults);
        return response;
    }

    public ProduceStartBeforeLiveEvaluationResponse StartBeforeLiveEvaluation(UserTransaction tx, ProduceStartBeforeLiveEvaluationRequest request)
    {
        var run = Load(tx);
        Ending.StartLiveEvaluation(run);
        run.SaveProgress();
        return new ProduceStartBeforeLiveEvaluationResponse();
    }

    public ProduceEndBeforeLiveEvaluationResponse EndBeforeLiveEvaluation(UserTransaction tx, ProduceEndBeforeLiveEvaluationRequest request)
    {
        var run = Load(tx);
        Ending.EndLiveEvaluation(run);
        run.SaveProgress();
        return new ProduceEndBeforeLiveEvaluationResponse();
    }

    public ProduceReadDearnessStoryResponse ReadDearnessStory(UserTransaction tx, ProduceReadDearnessStoryRequest request)
    {
        var run = Load(tx);
        Ending.ReadDearnessStory(run);
        run.SaveProgress();
        return new ProduceReadDearnessStoryResponse();
    }

    public ProduceEndResponse End(UserTransaction tx, ProduceEndRequest request)
    {
        var run = Load(tx);
        if (SelectionMemories.IsSelection(run))
        {
            var selection = ProduceFinish.EndSelection(run, request.UserMemoryId);
            run.SaveProgress();
            return new ProduceEndResponse { SelectionMemory = selection };
        }
        var memory = ProduceFinish.End(run, request.UserMemoryId, request.IsDefaultImageMemory);
        run.SaveProgress();
        return new ProduceEndResponse { Memory = memory };
    }

    public ProduceRerollMemoryResponse RerollMemory(UserTransaction tx, ProduceRerollMemoryRequest request)
    {
        var run = Load(tx);
        ProduceFinish.Reroll(run);
        run.SaveProgress();
        return new ProduceRerollMemoryResponse();
    }

    public ProduceResultResponse Result(UserTransaction tx, ProduceResultRequest request, Daily.ScoreRush scoreRush, Social.ProducerRankings? rankings = null)
    {
        var run = Load(tx);
        var rewards = ProduceFinish.Result(run, request);
        var selected = request.MemoryNumber == 0 ? run.Progress.ResultMemory : tx.All<UserProduceRerollMemory>().FirstOrDefault(r => r.Number == request.MemoryNumber)?.ResultMemory;
        var memoryId = request.IsMemoryExchanged ? "" : selected?.UserMemoryId ?? "";
        var highScore = scoreRush.Finish(tx, run.Progress, MemoryRoll.Grade(run, run.Progress.ProduceScore), memoryId);
        run.SaveProgress();
        var response = new ProduceResultResponse { HighScoreUpdateResult = highScore, RecommendEasyMode = EasyMode.Recommend(run), ProducerRankingResult = rankings?.FinishProduce(tx, run.Progress, selected?.UserMemoryId ?? "") };
        response.RewardResults.AddRange(rewards);
        return response;
    }

    public ProduceExcludeProduceCardResponse ExcludeProduceCard(UserTransaction tx, ProduceExcludeProduceCardRequest request)
    {
        var run = Load(tx);
        Choices.Exclude(run, request.PickIndex);
        run.SaveProgress();
        return new ProduceExcludeProduceCardResponse();
    }

    public ProduceStepShopRerollResponse StepShopReroll(UserTransaction tx, ProduceStepShopRerollRequest request)
    {
        var run = Load(tx);
        Shop.Reroll(run);
        run.SaveProgress();
        return new ProduceStepShopRerollResponse();
    }

    public ProduceSaveResponse Save(UserTransaction tx, ProduceSaveRequest request)
    {
        var run = Load(tx);
        run.Progress.IsInterrupted = true;
        run.SaveProgress();
        return new ProduceSaveResponse();
    }

    public ProduceCheckProgressResponse CheckProgress(UserTransaction tx, ProduceCheckProgressRequest request)
    {
        var run = new ProduceRun(tx, master, random) { Logger = logger };
        if (!run.IsActive)
        {
            return new ProduceCheckProgressResponse();
        }
        Choices.Repair(run);
        var stored = tx.FindLocal<ProduceStartResponse>(SessionTable, "current")?.DeviceProduceUuid ?? "";
        if (stored.Length == 0 || request.DeviceProduceUuid == stored)
        {
            return new ProduceCheckProgressResponse { IsCurrentProduce = true, IsInterrupted = true };
        }
        if (request.ClientProduceUuid.Length > 0 && request.ClientProduceUuid == tx.FindLocal<StringValue>(SessionTable, "client")?.Value)
        {
            return new ProduceCheckProgressResponse { IsCurrentProduce = true, IsInterrupted = true, DeviceProduceUuid = stored };
        }
        return new ProduceCheckProgressResponse { IsInterrupted = true };
    }

    public ProduceRestartResponse Restart(UserTransaction tx)
    {
        var run = Load(tx);
        var session = tx.FindLocal<ProduceStartResponse>(SessionTable, "current") ?? new ProduceStartResponse { ProduceUuid = Guid.NewGuid().ToString() };
        session.DeviceProduceUuid = Guid.NewGuid().ToString();
        tx.PutLocal(SessionTable, session, "current");
        tx.DeleteLocal(SessionTable, "client");
        run.Progress.HasInterruptedBefore = true;
        Choices.Repair(run);
        run.SaveProgress();
        return new ProduceRestartResponse { DeviceProduceUuid = session.DeviceProduceUuid };
    }

    public ProduceStepSkipResponse StepSkip(UserTransaction tx)
    {
        var run = Load(tx);
        RequireStep(run, ProduceStepType.Unknown);
        var before = run.Progress.Stamina;
        run.ChangeStamina(run.Progress.MaxStamina * run.Setting.StepSkipStaminaRecoveryPermil / 1000);
        EndStep(run);
        run.SaveProgress();
        return new ProduceStepSkipResponse { BeforeStamina = before, AfterStamina = run.Progress.Stamina };
    }

    private static int Refreshes(ProduceRun run)
    {
        return run.Transaction.All<UserProduceProgressSchedule>().Count(s => s.SelectedStepType == ProduceStepType.Refresh);
    }

    private bool MustSkip(ProduceRun run, UserProduceProgressSchedule schedule)
    {
        var offered = schedule.StepTypes.Where(t => t != ProduceStepType.Refresh).ToList();
        return run.Produce.MaxRefreshCount > 0 && Refreshes(run) >= run.Produce.MaxRefreshCount && offered.Count > 0 && offered.All(t => LessonStamina(schedule, t) > run.Progress.Stamina);
    }

    private int LessonStamina(UserProduceProgressSchedule schedule, ProduceStepType type)
    {
        if (SelfLesson(type) is { } kind)
        {
            var id = LessonId(schedule, kind.Parameter, kind.Sp);
            return master.All<Master.ProduceStepSelfLesson>().FirstOrDefault(l => l.Id == id)?.Stamina ?? 0;
        }
        return OpenLessons.Kind(type) is null ? 0 : master.All<Master.ProduceStepOpenLesson>().FirstOrDefault(l => l.Id == OpenLessons.LessonId(schedule, type))?.Stamina ?? 0;
    }

    public ProduceRetireResponse Retire(UserTransaction tx)
    {
        var run = Load(tx);
        foreach (var row in tx.All<UserProduceRerollMemory>().ToList())
        {
            tx.Delete(row);
        }
        run.Progress.InProgressStep = false;
        run.Progress.Status = ProduceProgressStatus.Finished;
        run.SaveProgress();
        return new ProduceRetireResponse();
    }

    private static void RequireAudition(ProduceRun run)
    {
        if (run.Progress.Status != ProduceProgressStatus.StepAction || !Audition.IsAudition(run.Progress.StepType))
        {
            throw GameErrorException.Invalid($"audition action while {run.Progress.Status} {run.Progress.StepType}");
        }
    }

    private string? ActivityEvent(ProduceRun run)
    {
        var layout = ProduceLayouts.For(run.Progress.ProduceId);
        var slot = layout is null ? 1 : layout.Take(run.Progress.StepNumber).Count(w => w.Steps.Contains(ProduceStepType.EventActivity));
        var produce = ProduceLayouts.SharedContentId(run.Progress.ProduceId);
        var prefix = $"event-detail-activity-{produce}-{slot:00}-";
        var plan = Business.PlanToken(run);
        var pool = master.All<Master.ProduceStepEventDetail>()
            .Select(d => d.Id)
            .Where(id => id.StartsWith(prefix, StringComparison.Ordinal))
            .Where(id => !id.Contains("-plan", StringComparison.Ordinal) || id.EndsWith("-" + plan, StringComparison.Ordinal))
            .ToList();
        if (pool.Count == 0)
        {
            logger.LogWarning("No activity events for {Prefix}", prefix);
            return null;
        }
        return pool[run.Random.Next(pool.Count)];
    }

    public ProduceStepRefreshResponse StepRefresh(UserTransaction tx, ProduceStepRefreshRequest request)
    {
        var run = Load(tx);
        var before = run.Progress.Stamina;
        SkillEngine.Fire(run, new TriggerContext(ProducePhaseType.StartRefresh), logger);
        var recovery = run.Progress.MaxStamina * run.Setting.RefreshStaminaRecoveryPermil / 1000;
        var rested = run.Progress.Stamina;
        run.ChangeStamina(recovery);
        if (tx.All<UserProduceProgressSchedule>().FirstOrDefault(s => s.StepNumber == run.Progress.StepNumber) is { } schedule)
        {
            schedule.RefreshStamina = run.Progress.Stamina - rested;
            tx.Put(schedule);
        }
        EndStep(run);
        run.SaveProgress();
        var response = new ProduceStepRefreshResponse { BeforeStamina = before, AfterStamina = run.Progress.Stamina };
        response.EffectResults.AddRange(run.EffectResults);
        return response;
    }

    private static void RequirePresentStep(ProduceRun run, bool allowLesson)
    {
        var type = run.Progress.StepType;
        var ok = type is ProduceStepType.FanPresent or ProduceStepType.Present || (allowLesson && LegendLessons.Kind(type) is not null && run.Progress.InProgressStep);
        if (run.Progress.Status != ProduceProgressStatus.StepAction || !ok)
        {
            throw GameErrorException.Invalid($"present action while {run.Progress.Status} {type}");
        }
    }

    public ProduceStepOpenLessonStartResponse StepOpenLessonStart(UserTransaction tx, ProduceStepOpenLessonStartRequest request)
    {
        var run = Load(tx);
        if (run.Progress.Status != ProduceProgressStatus.StepAction)
        {
            throw GameErrorException.Invalid($"open lesson start while {run.Progress.Status}");
        }
        var (before, after) = OpenLessons.Start(run);
        run.SaveProgress();
        var response = new ProduceStepOpenLessonStartResponse { BeforeStamina = before, AfterStamina = after };
        response.EffectResults.AddRange(run.EffectResults);
        return response;
    }

    public ProduceStepOpenLessonEndResponse StepOpenLessonEnd(UserTransaction tx, ProduceStepOpenLessonEndRequest request)
    {
        var run = Load(tx);
        if (run.Progress.Status != ProduceProgressStatus.StepAction)
        {
            throw GameErrorException.Invalid($"open lesson end while {run.Progress.Status}");
        }
        var gold = RushRun.FinishLesson(run);
        var rewards = OpenLessons.End(run);
        EndStep(run);
        run.SaveProgress();
        var response = new ProduceStepOpenLessonEndResponse();
        response.RewardResults.AddRange(rewards);
        if (gold is not null)
        {
            response.RewardResults.Add(gold);
        }
        response.EffectResults.AddRange(run.EffectResults);
        return response;
    }

    public ProduceStepLessonStartResponse StepLessonStart(UserTransaction tx, ProduceStepLessonStartRequest request)
    {
        var run = Load(tx);
        if (run.Progress.Status != ProduceProgressStatus.StepAction)
        {
            throw GameErrorException.Invalid($"lesson start while {run.Progress.Status}");
        }
        LegendLessons.Start(run);
        SupportUpgrades.Apply(run);
        run.SaveProgress();
        var response = new ProduceStepLessonStartResponse();
        response.EffectResults.AddRange(run.EffectResults);
        return response;
    }

    public ProduceStepLessonEndResponse StepLessonEnd(UserTransaction tx, ProduceStepLessonEndRequest request)
    {
        var run = Load(tx);
        if (run.Progress.Status != ProduceProgressStatus.StepAction)
        {
            throw GameErrorException.Invalid($"lesson end while {run.Progress.Status}");
        }
        LegendLessons.End(run, request.ExamEndResult ?? new ProduceExamEndResult());
        run.SaveProgress();
        var response = new ProduceStepLessonEndResponse();
        response.EffectResults.AddRange(run.EffectResults);
        return response;
    }

    private static void RequireStep(ProduceRun run, ProduceStepType type)
    {
        if (run.Progress.Status != ProduceProgressStatus.StepAction || run.Progress.StepType != type)
        {
            throw GameErrorException.Invalid($"{type} action while {run.Progress.Status} {run.Progress.StepType}");
        }
    }

    private void EndStep(ProduceRun run)
    {
        var p = run.Progress;
        p.InProgressStep = false;
        p.ProduceNavigationAuditionNumber = ProduceStarter.NavigationNumber(master, run.Produce.ProduceNavigationAuditionId, run.Random);
        if (SupportCardEventStep(p.StepType) && EventEngine.NextSupportCardEvent(run, false) is { } supportEvent)
        {
            EventEngine.Begin(run, supportEvent, ProduceProgressStatus.AfterStepSupportCardEvent);
            return;
        }
        if (FirstStar.BeginAfterStepStory(run) || Hif.BeginAfterStepStory(run))
        {
            return;
        }
        p.Status = ProduceProgressStatus.SelectNextStep;
        p.EffectStepType = ProduceStepType.Unknown;
        p.EffectStepId = "";
        p.OriginStepType = ProduceStepType.Unknown;
    }

    private static bool SupportCardEventStep(ProduceStepType type)
    {
        return type is not (ProduceStepType.Unknown or ProduceStepType.Refresh or ProduceStepType.AuditionMid1 or ProduceStepType.AuditionMid2 or ProduceStepType.AuditionFinal or ProduceStepType.Shop);
    }

    private Master.ProduceStepSelfLesson CurrentSelfLesson(ProduceRun run)
    {
        if (SelfLesson(run.Progress.StepType) is null)
        {
            throw GameErrorException.Invalid($"{run.Progress.StepType} is not a self lesson");
        }
        return master.All<Master.ProduceStepSelfLesson>().FirstOrDefault(l => l.Id == run.Progress.StepId)
            ?? throw GameErrorException.NotFound(run.Progress.StepId);
    }

    private static (ProduceParameterType Parameter, bool Sp)? SelfLesson(ProduceStepType type) => type switch
    {
        ProduceStepType.SelfLessonVocalNormal => (ProduceParameterType.Vocal, false),
        ProduceStepType.SelfLessonVocalSp => (ProduceParameterType.Vocal, true),
        ProduceStepType.SelfLessonDanceNormal => (ProduceParameterType.Dance, false),
        ProduceStepType.SelfLessonDanceSp => (ProduceParameterType.Dance, true),
        ProduceStepType.SelfLessonVisualNormal => (ProduceParameterType.Visual, false),
        ProduceStepType.SelfLessonVisualSp => (ProduceParameterType.Visual, true),
        _ => null,
    };

    private static string LessonId(UserProduceProgressSchedule schedule, ProduceParameterType parameter, bool sp) => (parameter, sp) switch
    {
        (ProduceParameterType.Vocal, false) => schedule.VocalProduceStepSelfLessonId,
        (ProduceParameterType.Vocal, true) => schedule.VocalSpProduceStepSelfLessonId,
        (ProduceParameterType.Dance, false) => schedule.DanceProduceStepSelfLessonId,
        (ProduceParameterType.Dance, true) => schedule.DanceSpProduceStepSelfLessonId,
        (ProduceParameterType.Visual, false) => schedule.VisualProduceStepSelfLessonId,
        _ => schedule.VisualSpProduceStepSelfLessonId,
    };
}
