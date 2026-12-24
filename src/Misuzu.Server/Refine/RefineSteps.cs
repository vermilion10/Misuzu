using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.State;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Refine;

public sealed class RefineSteps(MasterStore master, RefineSeasons seasons, RefineRecords records, Random random)
{
    public RefineCheckProgressResponse CheckProgress(UserTransaction tx, RefineCheckProgressRequest request)
    {
        if (!RefineRun.IsActive(tx.Single<UserRefineProgress>()))
        {
            return new RefineCheckProgressResponse();
        }
        var uuid = RefineRun.Uuid(tx);
        return new RefineCheckProgressResponse { DeviceRefineUuid = uuid, IsCurrentRefine = uuid.Length > 0 && uuid == request.DeviceRefineUuid, IsInterrupted = true };
    }

    public RefineStartResponse Start(UserTransaction tx, RefineStartRequest request)
    {
        return new RefineStartResponse { DeviceRefineUuid = RefineStarter.Start(tx, master, seasons, random, request) };
    }

    public RefineRestartResponse Restart(UserTransaction tx)
    {
        var run = Load(tx, null);
        run.Progress.HasInterruptedBefore = true;
        run.Save();
        return new RefineRestartResponse { DeviceRefineUuid = RefineRun.NewUuid(tx) };
    }

    public RefineSaveResponse Save(UserTransaction tx, RefineSaveRequest request)
    {
        var run = Load(tx, request.DeviceRefineUuid);
        run.Progress.IsInterrupted = true;
        run.Save();
        return new RefineSaveResponse();
    }

    public RefineRetireResponse Retire(UserTransaction tx)
    {
        var progress = tx.Single<UserRefineProgress>();
        if (RefineRun.IsActive(progress))
        {
            progress.StatusType = RefineProgressStatusType.Finished;
            progress.IsInterrupted = false;
            tx.Put(progress);
        }
        return new RefineRetireResponse();
    }

    public RefineReadAdvResponse ReadAdv(UserTransaction tx, RefineReadAdvRequest request)
    {
        var run = Load(tx, request.DeviceRefineUuid);
        var p = run.Progress;
        var type = master.All<Master.RefineAdv>().FirstOrDefault(a => a.AssetId == request.AssetId)?.Type ?? throw GameErrorException.NotFound($"refine adv {request.AssetId}");
        var expected = p.StatusType switch
        {
            RefineProgressStatusType.OpeningAdv => RefineAdvType.Opening,
            RefineProgressStatusType.Result => p.IsFailed ? RefineAdvType.Failure : RefineAdvType.Success,
            _ => RefineAdvType.Unknown,
        };
        if (type != expected)
        {
            throw GameErrorException.Invalid($"refine adv {request.AssetId} while {p.StatusType}");
        }
        if (type == RefineAdvType.Opening)
        {
            p.StatusType = RefineProgressStatusType.SectionStepSelect;
            p.SectionNumber = 1;
            p.SectionStepNumber = 1;
            run.Queue(RefineActionType.SelectPresentGroup, RefinePresents.StartAction);
        }
        if (tx.Find<UserRefineAdv>(request.AssetId) is null)
        {
            tx.Put(new UserRefineAdv { AssetId = request.AssetId });
        }
        run.Save();
        return new RefineReadAdvResponse();
    }

    public RefineSectionStepSelectResponse SectionStepSelect(UserTransaction tx, RefineSectionStepSelectRequest request)
    {
        var run = Load(tx, request.DeviceRefineUuid);
        run.Require(RefineProgressStatusType.SectionStepSelect);
        run.RequireNoAction();
        var p = run.Progress;
        var row = run.Step;
        if (!row.SelectableStepTypes.Contains(request.StepType))
        {
            throw GameErrorException.Invalid($"{request.StepType} is not offered at refine step {p.SectionNumber}-{p.SectionStepNumber}");
        }
        row.SelectedStepType = request.StepType;
        tx.Put(row);
        if (tx.Find<UserRefineProgressSectionStep>(p.SectionNumber + 1, 1) is { } next)
        {
            if (RefineLessons.IsLesson(request.StepType))
            {
                RefineLessons.SetThresholds(next, tx.All<UserRefineProgressSectionStep>().Where(s => s.SectionStepNumber == 1 && s.SectionNumber <= p.SectionNumber).Select(s => s.SelectedStepType).ToList());
            }
            tx.Put(next);
        }
        p.StatusType = RefineProgressStatusType.SectionStepStart;
        p.LessonStatusType = RefineLessons.IsLesson(request.StepType) ? RefineStepLessonStatusType.Start : RefineStepLessonStatusType.Unknown;
        p.AuditionStatusType = request.StepType == RefineStepType.Audition ? RefineStepAuditionStatusType.Start : RefineStepAuditionStatusType.Unknown;
        run.Save();
        return new RefineSectionStepSelectResponse();
    }

    public RefineStepLessonStartResponse StepLessonStart(UserTransaction tx, RefineStepLessonStartRequest request)
    {
        Act(tx, request.DeviceRefineUuid, RefineLessons.Start);
        return new RefineStepLessonStartResponse();
    }

    public RefineStepLessonExamEndResponse StepLessonExamEnd(UserTransaction tx, RefineStepLessonExamEndRequest request)
    {
        Act(tx, request.DeviceRefineUuid, run => RefineLessons.ExamEnd(run, request));
        return new RefineStepLessonExamEndResponse();
    }

    public RefineStepLessonContinueResponse StepLessonContinue(UserTransaction tx, RefineStepLessonContinueRequest request)
    {
        Act(tx, request.DeviceRefineUuid, RefineLessons.Continue);
        return new RefineStepLessonContinueResponse();
    }

    public RefineStepLessonExamResultResponse StepLessonExamResult(UserTransaction tx, RefineStepLessonExamResultRequest request)
    {
        var response = new RefineStepLessonExamResultResponse();
        Act(tx, request.DeviceRefineUuid, run => response = RefineLessons.ExamResult(run, request.ExamMissionNumbers));
        return response;
    }

    public RefineStepLessonEndResponse StepLessonEnd(UserTransaction tx, RefineStepLessonEndRequest request)
    {
        var response = new RefineStepLessonEndResponse();
        response.EffectResults.AddRange(Act(tx, request.DeviceRefineUuid, RefineLessons.End).EffectResults);
        return response;
    }

    public RefineStepAuditionStartResponse StepAuditionStart(UserTransaction tx, RefineStepAuditionStartRequest request)
    {
        Act(tx, request.DeviceRefineUuid, RefineAuditions.Start);
        return new RefineStepAuditionStartResponse();
    }

    public RefineStepAuditionExamEndResponse StepAuditionExamEnd(UserTransaction tx, RefineStepAuditionExamEndRequest request)
    {
        Act(tx, request.DeviceRefineUuid, run => RefineAuditions.ExamEnd(run, request));
        return new RefineStepAuditionExamEndResponse();
    }

    public RefineStepAuditionContinueResponse StepAuditionContinue(UserTransaction tx, RefineStepAuditionContinueRequest request)
    {
        Act(tx, request.DeviceRefineUuid, RefineAuditions.Continue);
        return new RefineStepAuditionContinueResponse();
    }

    public RefineStepAuditionExamResultResponse StepAuditionExamResult(UserTransaction tx, RefineStepAuditionExamResultRequest request)
    {
        var response = new RefineStepAuditionExamResultResponse();
        Act(tx, request.DeviceRefineUuid, run => response = RefineAuditions.ExamResult(run, request.ExamMissionNumbers));
        return response;
    }

    public RefineStepAuditionEndResponse StepAuditionEnd(UserTransaction tx, RefineStepAuditionEndRequest request)
    {
        Act(tx, request.DeviceRefineUuid, RefineAuditions.End);
        return new RefineStepAuditionEndResponse();
    }

    public RefineStepSetupStartResponse StepSetupStart(UserTransaction tx, RefineStepSetupStartRequest request)
    {
        Act(tx, request.DeviceRefineUuid, RefineSetups.Start);
        return new RefineStepSetupStartResponse();
    }

    public RefineStepSetupBuyResponse StepSetupBuy(UserTransaction tx, RefineStepSetupBuyRequest request)
    {
        var response = new RefineStepSetupBuyResponse();
        Act(tx, request.DeviceRefineUuid, run => RefineSetups.Buy(run, request, response));
        return response;
    }

    public RefineStepSetupCustomizeResponse StepSetupCustomize(UserTransaction tx, RefineStepSetupCustomizeRequest request)
    {
        var response = new RefineStepSetupCustomizeResponse();
        Act(tx, request.DeviceRefineUuid, run => (response.BeforeProducePoint, response.AfterProducePoint) = RefineSetups.Customize(run, request));
        return response;
    }

    public RefineStepSetupRerollResponse StepSetupReroll(UserTransaction tx, RefineStepSetupRerollRequest request)
    {
        Act(tx, request.DeviceRefineUuid, RefineSetups.Reroll);
        return new RefineStepSetupRerollResponse();
    }

    public RefineStepSetupEndResponse StepSetupEnd(UserTransaction tx, RefineStepSetupEndRequest request)
    {
        Act(tx, request.DeviceRefineUuid, RefineSetups.End);
        return new RefineStepSetupEndResponse();
    }

    public RefineActionPresentStartResponse ActionPresentStart(UserTransaction tx, RefineActionPresentStartRequest request)
    {
        Act(tx, request.DeviceRefineUuid, RefinePresents.StartParks);
        return new RefineActionPresentStartResponse();
    }

    public RefineActionPresentReceiveResponse ActionPresentReceive(UserTransaction tx, RefineActionPresentReceiveRequest request)
    {
        var response = new RefineActionPresentReceiveResponse();
        var acted = Act(tx, request.DeviceRefineUuid, run => response.ProvidedRewards.AddRange(RefinePresents.ReceiveParks(run, request.Number, request.RewardIndexes)));
        response.EffectResults.AddRange(acted.EffectResults);
        return response;
    }

    public RefineActionPresentRerollResponse ActionPresentReroll(UserTransaction tx, RefineActionPresentRerollRequest request)
    {
        Act(tx, request.DeviceRefineUuid, run => RefinePresents.RerollPark(run, request.Number, request.RewardIndex));
        return new RefineActionPresentRerollResponse();
    }

    public RefineActionPresentEndResponse ActionPresentEnd(UserTransaction tx, RefineActionPresentEndRequest request)
    {
        var response = new RefineActionPresentEndResponse();
        response.EffectResults.AddRange(Act(tx, request.DeviceRefineUuid, RefinePresents.EndParks).EffectResults);
        return response;
    }

    public RefineActionPresentGroupStartResponse ActionPresentGroupStart(UserTransaction tx, RefineActionPresentGroupStartRequest request)
    {
        Act(tx, request.DeviceRefineUuid, RefinePresents.StartGroup);
        return new RefineActionPresentGroupStartResponse();
    }

    public RefineActionPresentGroupReceiveResponse ActionPresentGroupReceive(UserTransaction tx, RefineActionPresentGroupReceiveRequest request)
    {
        var response = new RefineActionPresentGroupReceiveResponse();
        Act(tx, request.DeviceRefineUuid, run => response.ProvidedRewards.AddRange(RefinePresents.ReceiveGroup(run, request.Number, request.RewardGroupIndex, request.RewardIndexes)));
        return response;
    }

    public RefineActionPresentGroupRerollResponse ActionPresentGroupReroll(UserTransaction tx, RefineActionPresentGroupRerollRequest request)
    {
        Act(tx, request.DeviceRefineUuid, run => RefinePresents.RerollGroup(run, request.Number, request.RewardIndex));
        return new RefineActionPresentGroupRerollResponse();
    }

    public RefineActionPresentGroupEndResponse ActionPresentGroupEnd(UserTransaction tx, RefineActionPresentGroupEndRequest request)
    {
        Act(tx, request.DeviceRefineUuid, RefinePresents.EndGroup);
        return new RefineActionPresentGroupEndResponse();
    }

    public RefineActionSubProduceCardStartResponse ActionSubProduceCardStart(UserTransaction tx, RefineActionSubProduceCardStartRequest request)
    {
        Act(tx, request.DeviceRefineUuid, run =>
        {
            run.RequireAction(RefineActionType.SwapSubProduceCard, RefineActionStatusType.Start);
            run.Progress.SubProduceCardSwapCount = 0;
            run.Progress.ActionStatusType = RefineActionStatusType.End;
        });
        return new RefineActionSubProduceCardStartResponse();
    }

    public RefineActionSubProduceCardSwapResponse ActionSubProduceCardSwap(UserTransaction tx, RefineActionSubProduceCardSwapRequest request)
    {
        Act(tx, request.DeviceRefineUuid, run =>
        {
            run.RequireAction(RefineActionType.SwapSubProduceCard, RefineActionStatusType.End);
            if (run.Progress.SubProduceCardSwapCount >= run.Setting.RefineActionSubProduceCardSwapCount)
            {
                throw GameErrorException.Invalid("no refine card swap left");
            }
            if (request.SubProduceCardIndex < 0 || request.SubProduceCardIndex >= run.SubCards.Count)
            {
                throw GameErrorException.Invalid($"no refine sub card at {request.SubProduceCardIndex}");
            }
            var card = run.DeckCard(request.ProduceCardIndex);
            var sub = run.SubCards[request.SubProduceCardIndex];
            if (run.Master.Find<Master.ProduceCard>(sub.ProduceCardId, 0)?.NoDeckDuplication == true && run.Deck().Any(c => c != card && c.ProduceCardId == sub.ProduceCardId))
            {
                throw GameErrorException.Invalid($"{sub.ProduceCardId} is already in the refine deck");
            }
            var added = RefineRun.Card(sub);
            run.AddSubCard(RefineRun.Card(card));
            run.RemoveSubCard(sub);
            run.DeleteCard(card);
            run.AddCard(added);
            run.Progress.SubProduceCardSwapCount++;
        });
        return new RefineActionSubProduceCardSwapResponse();
    }

    public RefineActionSubProduceCardEndResponse ActionSubProduceCardEnd(UserTransaction tx, RefineActionSubProduceCardEndRequest request)
    {
        Act(tx, request.DeviceRefineUuid, run =>
        {
            run.RequireAction(RefineActionType.SwapSubProduceCard, RefineActionStatusType.End);
            run.FinishAction();
        });
        return new RefineActionSubProduceCardEndResponse();
    }

    public RefineDiscardDrinkResponse DiscardDrink(UserTransaction tx, RefineDiscardDrinkRequest request)
    {
        Act(tx, request.DeviceRefineUuid, run =>
        {
            var drinks = run.Progress.ProduceDrinkIds;
            if (request.DrinkIndexes.Count == 0 || request.DrinkIndexes.Distinct().Count() != request.DrinkIndexes.Count || request.DrinkIndexes.Any(i => i < 0 || i >= drinks.Count))
            {
                throw GameErrorException.Invalid($"refine drinks [{string.Join(",", request.DrinkIndexes)}] of {drinks.Count}");
            }
            foreach (var index in request.DrinkIndexes.OrderByDescending(i => i))
            {
                drinks.RemoveAt(index);
            }
        });
        return new RefineDiscardDrinkResponse();
    }

    public RefineActivateEffectResponse ActivateEffect(UserTransaction tx, RefineActivateEffectRequest request)
    {
        var response = new RefineActivateEffectResponse();
        response.EffectResults.AddRange(Act(tx, request.DeviceRefineUuid, run => RefineEffects.Activate(run, request.PickIndexes)).EffectResults);
        return response;
    }

    public RefineEffectRewardRerollResponse EffectRewardReroll(UserTransaction tx, RefineEffectRewardRerollRequest request)
    {
        Act(tx, request.DeviceRefineUuid, run => RefineEffects.RerollReward(run, request.RewardIndex));
        return new RefineEffectRewardRerollResponse();
    }

    public RefineResultResponse Result(UserTransaction tx, RefineResultRequest request)
    {
        var response = new RefineResultResponse();
        Act(tx, request.DeviceRefineUuid, run =>
        {
            run.Require(RefineProgressStatusType.Result);
            response = records.Result(run);
            run.Progress.StatusType = RefineProgressStatusType.Finished;
        });
        return response;
    }

    private RefineRun Act(UserTransaction tx, string deviceRefineUuid, Action<RefineRun> action)
    {
        var run = Load(tx, deviceRefineUuid);
        action(run);
        run.Save();
        return run;
    }

    private RefineRun Load(UserTransaction tx, string? deviceRefineUuid)
    {
        var progress = tx.Single<UserRefineProgress>();
        if (!RefineRun.IsActive(progress))
        {
            throw GameErrorException.Invalid("no refine run is open");
        }
        var uuid = RefineRun.Uuid(tx);
        if (deviceRefineUuid is not null && uuid.Length > 0 && uuid != deviceRefineUuid)
        {
            throw new GameErrorException(ErrorCode.RefineUuidInvalid, "the refine run is open on another device");
        }
        var season = seasons.Get(progress.RefineId, tx.Now);
        progress.RefineEndTime = season.EndTime;
        progress.IsInterrupted = false;
        return new RefineRun(tx, master, seasons, season, progress, random);
    }
}
