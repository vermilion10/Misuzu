using Campus.Common.Proto.Client.Api;
using Google.Protobuf.WellKnownTypes;
using Misuzu.Server.Refine;
using Misuzu.Server.State;

namespace Misuzu.Server.Handlers;

public static class RefineHandlers
{
    public static void Register(GrpcDispatcher dispatcher, MasterStore master, ReplayStore replay, RefineSeasons seasons, Social.Friends friends, Random random)
    {
        var records = new RefineRecords(master, replay, seasons);
        var steps = new RefineSteps(master, seasons, records, random);
        dispatcher.Map<Empty>("/client.api.Refine/Top", (_, tx) => records.Top(tx));
        dispatcher.Map<RefineUpdateMemoryDeckRequest>("/client.api.Refine/UpdateMemoryDeck", (request, tx) =>
        {
            RefineStarter.UpdateMemoryDeck(tx, master, request);
            return new RefineUpdateMemoryDeckResponse();
        });
        dispatcher.Map<RefineRankingRequest>("/client.api.Refine/Ranking", (request, tx) => friends.MarkBlocked(tx, records.Ranking(tx, request)));
        dispatcher.Map<RefineHistoryRequest>("/client.api.Refine/History", (request, tx) => records.History(tx, request));
        dispatcher.Map<Empty>("/client.api.Refine/Restart", (_, tx) => steps.Restart(tx));
        dispatcher.Map<Empty>("/client.api.Refine/Retire", (_, tx) => steps.Retire(tx));
        dispatcher.Map<RefineCheckProgressRequest>("/client.api.Refine/CheckProgress", (request, tx) => steps.CheckProgress(tx, request));
        dispatcher.Map<RefineStartRequest>("/client.api.Refine/Start", (request, tx) => steps.Start(tx, request));
        dispatcher.Map<RefineSaveRequest>("/client.api.Refine/Save", (request, tx) => steps.Save(tx, request));
        dispatcher.Map<RefineReadAdvRequest>("/client.api.Refine/ReadAdv", (request, tx) => steps.ReadAdv(tx, request));
        dispatcher.Map<RefineSectionStepSelectRequest>("/client.api.Refine/SectionStepSelect", (request, tx) => steps.SectionStepSelect(tx, request));
        dispatcher.Map<RefineStepAuditionStartRequest>("/client.api.Refine/StepAuditionStart", (request, tx) => steps.StepAuditionStart(tx, request));
        dispatcher.Map<RefineStepAuditionExamEndRequest>("/client.api.Refine/StepAuditionExamEnd", (request, tx) => steps.StepAuditionExamEnd(tx, request));
        dispatcher.Map<RefineStepAuditionExamResultRequest>("/client.api.Refine/StepAuditionExamResult", (request, tx) => steps.StepAuditionExamResult(tx, request));
        dispatcher.Map<RefineStepAuditionContinueRequest>("/client.api.Refine/StepAuditionContinue", (request, tx) => steps.StepAuditionContinue(tx, request));
        dispatcher.Map<RefineStepAuditionEndRequest>("/client.api.Refine/StepAuditionEnd", (request, tx) => steps.StepAuditionEnd(tx, request));
        dispatcher.Map<RefineStepLessonStartRequest>("/client.api.Refine/StepLessonStart", (request, tx) => steps.StepLessonStart(tx, request));
        dispatcher.Map<RefineStepLessonExamEndRequest>("/client.api.Refine/StepLessonExamEnd", (request, tx) => steps.StepLessonExamEnd(tx, request));
        dispatcher.Map<RefineStepLessonExamResultRequest>("/client.api.Refine/StepLessonExamResult", (request, tx) => steps.StepLessonExamResult(tx, request));
        dispatcher.Map<RefineStepLessonContinueRequest>("/client.api.Refine/StepLessonContinue", (request, tx) => steps.StepLessonContinue(tx, request));
        dispatcher.Map<RefineStepLessonEndRequest>("/client.api.Refine/StepLessonEnd", (request, tx) => steps.StepLessonEnd(tx, request));
        dispatcher.Map<RefineStepSetupStartRequest>("/client.api.Refine/StepSetupStart", (request, tx) => steps.StepSetupStart(tx, request));
        dispatcher.Map<RefineStepSetupBuyRequest>("/client.api.Refine/StepSetupBuy", (request, tx) => steps.StepSetupBuy(tx, request));
        dispatcher.Map<RefineStepSetupCustomizeRequest>("/client.api.Refine/StepSetupCustomize", (request, tx) => steps.StepSetupCustomize(tx, request));
        dispatcher.Map<RefineStepSetupRerollRequest>("/client.api.Refine/StepSetupReroll", (request, tx) => steps.StepSetupReroll(tx, request));
        dispatcher.Map<RefineStepSetupEndRequest>("/client.api.Refine/StepSetupEnd", (request, tx) => steps.StepSetupEnd(tx, request));
        dispatcher.Map<RefineActionPresentStartRequest>("/client.api.Refine/ActionPresentStart", (request, tx) => steps.ActionPresentStart(tx, request));
        dispatcher.Map<RefineActionPresentReceiveRequest>("/client.api.Refine/ActionPresentReceive", (request, tx) => steps.ActionPresentReceive(tx, request));
        dispatcher.Map<RefineActionPresentRerollRequest>("/client.api.Refine/ActionPresentReroll", (request, tx) => steps.ActionPresentReroll(tx, request));
        dispatcher.Map<RefineActionPresentEndRequest>("/client.api.Refine/ActionPresentEnd", (request, tx) => steps.ActionPresentEnd(tx, request));
        dispatcher.Map<RefineActionPresentGroupStartRequest>("/client.api.Refine/ActionPresentGroupStart", (request, tx) => steps.ActionPresentGroupStart(tx, request));
        dispatcher.Map<RefineActionPresentGroupReceiveRequest>("/client.api.Refine/ActionPresentGroupReceive", (request, tx) => steps.ActionPresentGroupReceive(tx, request));
        dispatcher.Map<RefineActionPresentGroupRerollRequest>("/client.api.Refine/ActionPresentGroupReroll", (request, tx) => steps.ActionPresentGroupReroll(tx, request));
        dispatcher.Map<RefineActionPresentGroupEndRequest>("/client.api.Refine/ActionPresentGroupEnd", (request, tx) => steps.ActionPresentGroupEnd(tx, request));
        dispatcher.Map<RefineActionSubProduceCardStartRequest>("/client.api.Refine/ActionSubProduceCardStart", (request, tx) => steps.ActionSubProduceCardStart(tx, request));
        dispatcher.Map<RefineActionSubProduceCardSwapRequest>("/client.api.Refine/ActionSubProduceCardSwap", (request, tx) => steps.ActionSubProduceCardSwap(tx, request));
        dispatcher.Map<RefineActionSubProduceCardEndRequest>("/client.api.Refine/ActionSubProduceCardEnd", (request, tx) => steps.ActionSubProduceCardEnd(tx, request));
        dispatcher.Map<RefineDiscardDrinkRequest>("/client.api.Refine/DiscardDrink", (request, tx) => steps.DiscardDrink(tx, request));
        dispatcher.Map<RefineActivateEffectRequest>("/client.api.Refine/ActivateEffect", (request, tx) => steps.ActivateEffect(tx, request));
        dispatcher.Map<RefineEffectRewardRerollRequest>("/client.api.Refine/EffectRewardReroll", (request, tx) => steps.EffectRewardReroll(tx, request));
        dispatcher.Map<RefineResultRequest>("/client.api.Refine/Result", (request, tx) => steps.Result(tx, request));
    }
}
