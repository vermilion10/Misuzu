using Google.Protobuf.WellKnownTypes;
using Campus.Common.Proto.Client.Api;
using Misuzu.Server.Produce;
using Misuzu.Server.State;

namespace Misuzu.Server.Handlers;

public static class ProduceHandlers
{
    public static void Register(GrpcDispatcher dispatcher, MasterStore master, ReplayStore replay, Random random, ILogger logger)
    {
        dispatcher.Map<ProduceStartRequest>("/client.api.Produce/Start", (request, tx) =>
            ProduceStarter.Start(tx, master, replay, request, random, logger));
        var steps = new ProduceSteps(master, random, logger);
        dispatcher.Map<ProduceReadAdvRequest>("/client.api.Produce/ReadAdv", (request, tx) => steps.ReadAdv(tx, request));
        dispatcher.Map<ProduceStepEventRequest>("/client.api.Produce/StepEvent", (request, tx) => steps.StepEvent(tx, request));
        dispatcher.Map<ProduceActivateEffectRequest>("/client.api.Produce/ActivateEffect", (request, tx) => steps.ActivateEffect(tx, request));
        dispatcher.Map<ProduceDiscardDrinkRequest>("/client.api.Produce/DiscardDrink", (request, tx) => steps.DiscardDrink(tx, request));
        dispatcher.Map<ProduceNextRequest>("/client.api.Produce/Next", (request, tx) => steps.Next(tx, request));
        dispatcher.Map<ProduceStepSelfLessonStartRequest>("/client.api.Produce/StepSelfLessonStart", (request, tx) => steps.StepSelfLessonStart(tx, request));
        dispatcher.Map<ProduceStepSelfLessonEndRequest>("/client.api.Produce/StepSelfLessonEnd", (request, tx) => steps.StepSelfLessonEnd(tx, request));
        dispatcher.Map<ProduceRerollSelectProduceCardRequest>("/client.api.Produce/RerollSelectProduceCard", (request, tx) => steps.RerollSelectProduceCard(tx, request));
        dispatcher.Map<ProduceStepBusinessStartRequest>("/client.api.Produce/StepBusinessStart", (request, tx) => steps.StepBusinessStart(tx, request));
        dispatcher.Map<ProduceStepBusinessSelectRequest>("/client.api.Produce/StepBusinessSelect", (request, tx) => steps.StepBusinessSelect(tx, request));
        dispatcher.Map<ProduceStepPresentStartRequest>("/client.api.Produce/StepPresentStart", (request, tx) => steps.StepPresentStart(tx, request));
        dispatcher.Map<ProduceStepPresentReceiveRequest>("/client.api.Produce/StepPresentReceive", (request, tx) => steps.StepPresentReceive(tx, request));
        dispatcher.Map<ProduceStepPresentEndRequest>("/client.api.Produce/StepPresentEnd", (request, tx) => steps.StepPresentEnd(tx, request));
        dispatcher.Map<ProduceStepShopStartRequest>("/client.api.Produce/StepShopStart", (request, tx) => steps.StepShopStart(tx, request));
        dispatcher.Map<ProduceStepShopBuyRequest>("/client.api.Produce/StepShopBuy", (request, tx) => steps.StepShopBuy(tx, request));
        dispatcher.Map<ProduceStepShopEndRequest>("/client.api.Produce/StepShopEnd", (request, tx) => steps.StepShopEnd(tx, request));
        dispatcher.Map<ProduceStepCustomizeStartRequest>("/client.api.Produce/StepCustomizeStart", (request, tx) => steps.StepCustomizeStart(tx, request));
        dispatcher.Map<ProduceStepCustomizeSelectRequest>("/client.api.Produce/StepCustomizeSelect", (request, tx) => steps.StepCustomizeSelect(tx, request));
        dispatcher.Map<ProduceStepCustomizeEndRequest>("/client.api.Produce/StepCustomizeEnd", (request, tx) => steps.StepCustomizeEnd(tx, request));
        dispatcher.Map<ProduceStepAuditionRefreshRequest>("/client.api.Produce/StepAuditionRefresh", (request, tx) => steps.StepAuditionRefresh(tx, request));
        dispatcher.Map<ProduceStepAuditionStartRequest>("/client.api.Produce/StepAuditionStart", (request, tx) => steps.StepAuditionStart(tx, request));
        dispatcher.Map<ProduceStepAuditionEndExamBattleRequest>("/client.api.Produce/StepAuditionEndExamBattle", (request, tx) => steps.StepAuditionEndExamBattle(tx, request));
        dispatcher.Map<ProduceContinueRequest>("/client.api.Produce/Continue", (request, tx) => steps.Continue(tx, request));
        dispatcher.Map<ProduceStepAuditionEndRequest>("/client.api.Produce/StepAuditionEnd", (request, tx) => steps.StepAuditionEnd(tx, request));
        dispatcher.Map<ProduceStartBeforeLiveEvaluationRequest>("/client.api.Produce/StartBeforeLiveEvaluation", (request, tx) => steps.StartBeforeLiveEvaluation(tx, request));
        dispatcher.Map<ProduceEndBeforeLiveEvaluationRequest>("/client.api.Produce/EndBeforeLiveEvaluation", (request, tx) => steps.EndBeforeLiveEvaluation(tx, request));
        dispatcher.Map<ProduceReadDearnessStoryRequest>("/client.api.Produce/ReadDearnessStory", (request, tx) => steps.ReadDearnessStory(tx, request));
        dispatcher.Map<ProduceEndRequest>("/client.api.Produce/End", (request, tx) => steps.End(tx, request));
        dispatcher.Map<ProduceRerollMemoryRequest>("/client.api.Produce/RerollMemory", (request, tx) => steps.RerollMemory(tx, request));
        dispatcher.Map<ProduceResultRequest>("/client.api.Produce/Result", (request, tx) => steps.Result(tx, request));
        dispatcher.Map<ProduceExcludeProduceCardRequest>("/client.api.Produce/ExcludeProduceCard", (request, tx) => steps.ExcludeProduceCard(tx, request));
        dispatcher.Map<ProduceStepShopRerollRequest>("/client.api.Produce/StepShopReroll", (request, tx) => steps.StepShopReroll(tx, request));
        dispatcher.Map<ProduceSaveRequest>("/client.api.Produce/Save", (request, tx) => steps.Save(tx, request));
        dispatcher.Map<ProduceCheckProgressRequest>("/client.api.Produce/CheckProgress", (request, tx) => steps.CheckProgress(tx, request));
        dispatcher.Map<ProduceStepLessonStartRequest>("/client.api.Produce/StepLessonStart", (request, tx) => steps.StepLessonStart(tx, request));
        dispatcher.Map<ProduceStepLessonEndRequest>("/client.api.Produce/StepLessonEnd", (request, tx) => steps.StepLessonEnd(tx, request));
        dispatcher.Map<Empty>("/client.api.Produce/Retire", (_, tx) => steps.Retire(tx));
        dispatcher.Map<ProduceStepRefreshRequest>("/client.api.Produce/StepRefresh", (request, tx) => steps.StepRefresh(tx, request));
    }
}
