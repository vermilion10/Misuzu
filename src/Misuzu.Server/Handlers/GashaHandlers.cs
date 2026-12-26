using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Misuzu.Server.Cards;

namespace Misuzu.Server.Handlers;

public static class GashaHandlers
{
    public static void Register(GrpcDispatcher dispatcher, Gacha gacha, CoinGacha coinGacha)
    {
        dispatcher.Map<GashaDrawRequest>("/client.api.Gasha/Draw", (request, tx) => gacha.Draw(tx, request));
        dispatcher.Map<GashaGetProbabilityRequest>("/client.api.Gasha/GetProbability", (request, tx) => new GashaGetProbabilityResponse { Probability = gacha.Rates(request.GashaId, tx.Now) });
        dispatcher.Map<GashaGetPrecautionRequest>("/client.api.Gasha/GetPrecaution", (request, tx) => new GashaGetPrecautionResponse { Precaution = gacha.Precaution(request.GashaId, tx.Now) });
        dispatcher.Map<GashaSelectPickupRequest>("/client.api.Gasha/SelectPickup", (request, tx) =>
        {
            gacha.SelectPickup(tx, request);
            return null;
        });
        dispatcher.Map<GashaDrawSelectPickupRequest>("/client.api.Gasha/DrawSelectPickup", (request, tx) => gacha.DrawSelectPickup(tx, request));
        dispatcher.Map<GashaGetSelectPickupProbabilityRequest>("/client.api.Gasha/GetSelectPickupProbability", (request, tx) => new GashaGetSelectPickupProbabilityResponse { Probability = gacha.SelectRates(tx, request.GashaId) });
        dispatcher.Map<GashaGetContinuousProbabilityRequest>("/client.api.Gasha/GetContinuousProbability", (request, _) => new GashaGetContinuousProbabilityResponse { Probability = gacha.ContinuousRates(request.GashaId) });
        dispatcher.Map<GashaGetPointExchangeRequest>("/client.api.Gasha/GetPointExchange", (request, tx) => gacha.PointExchange(tx, request.GashaPointId));
        dispatcher.Map<GashaExchangePointRequest>("/client.api.Gasha/ExchangePoint", (request, tx) => gacha.ExchangePoint(tx, request));
        dispatcher.Map<Google.Protobuf.WellKnownTypes.Empty>("/client.api.Gasha/ExpirePoint", (_, tx) => gacha.ExpirePoints(tx));
        dispatcher.Map<GashaDrawContinuousRequest>("/client.api.Gasha/DrawContinuous", (request, tx) => gacha.DrawContinuous(tx, request));
        dispatcher.Map<GashaPickContinuousDrawRewardCountRequest>("/client.api.Gasha/PickContinuousDrawRewardCount", (request, tx) => gacha.PickContinuous(tx, request.GashaId));
        dispatcher.Map<GashaContinueDrawContinuousRequest>("/client.api.Gasha/ContinueDrawContinuous", (request, tx) => gacha.ContinueContinuous(tx, request.GashaId));
        dispatcher.Map<GashaResumeContinuousRequest>("/client.api.Gasha/ResumeContinuous", (request, tx) => gacha.ResumeContinuous(tx, request.GashaId));
        dispatcher.Map<GashaFinishContinuousRequest>("/client.api.Gasha/FinishContinuous", (request, tx) => gacha.FinishContinuous(tx, request.GashaId));
        dispatcher.Map<GashaReportShareSnsContinuousMissionRequest>("/client.api.Gasha/ReportShareSnsContinuousMission", (request, tx) =>
        {
            tx.Track(MissionType.IncrementGashaContinuousSnsShareCount, 1, [request.GashaId]);
            return null;
        });
        dispatcher.Map<Google.Protobuf.WellKnownTypes.Empty>("/client.api.CoinGasha/List", (_, tx) => coinGacha.List(tx));
        dispatcher.Map<CoinGashaGetRequest>("/client.api.CoinGasha/Get", (request, tx) => coinGacha.Get(tx, request.CoinGashaId));
        dispatcher.Map<CoinGashaDrawRequest>("/client.api.CoinGasha/Draw", (request, tx) => coinGacha.Draw(tx, request));
        dispatcher.Map<CoinGashaResetBoxRequest>("/client.api.CoinGasha/ResetBox", (request, tx) => coinGacha.ResetBox(tx, request.CoinGashaId));
    }
}
