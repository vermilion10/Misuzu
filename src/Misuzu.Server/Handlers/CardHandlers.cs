using Campus.Common.Proto.Client.Api;
using Misuzu.Server.Cards;
using Misuzu.Server.State;

namespace Misuzu.Server.Handlers;

public static class CardHandlers
{
    public static void Register(GrpcDispatcher dispatcher, MasterStore master)
    {
        var growth = new CardGrowth(master);

        dispatcher.Map<SupportCardEnhanceRequest>("/client.api.SupportCard/Enhance", (request, tx) =>
        {
            growth.EnhanceSupportCard(tx, request.SupportCardId, request.Level);
            return null;
        });

        dispatcher.Map<SupportCardUpgradeLevelLimitRankRequest>("/client.api.SupportCard/UpgradeLevelLimitRank", (request, tx) =>
        {
            growth.UpgradeSupportCardLimit(tx, request.SupportCardId, request.AfterRank);
            return null;
        });

        dispatcher.Map<SupportCardExchangeRequest>("/client.api.SupportCard/Exchange", (request, tx) =>
        {
            growth.ExchangeSupportCards(tx, request.Parameters);
            return null;
        });

        dispatcher.Map<IdolCardUpgradeLevelLimitRankRequest>("/client.api.IdolCard/UpgradeLevelLimitRank", (request, tx) =>
        {
            growth.UpgradeIdolCardLimit(tx, request.IdolCardId, request.AfterRank);
            return null;
        });

        dispatcher.Map<IdolCardUpgradePotentialRankRequest>("/client.api.IdolCard/UpgradePotentialRank", (request, tx) =>
        {
            growth.UpgradeIdolCardPotential(tx, request.IdolCardId, request.AfterRank);
            return null;
        });

        dispatcher.Map<IdolCardUpgradePrimaStellaRequest>("/client.api.IdolCard/UpgradePrimaStella", (request, tx) =>
        {
            growth.UpgradePrimaStella(tx, request.IdolCardId);
            return null;
        });

        dispatcher.Map<IdolCardReleaseRequest>("/client.api.IdolCard/Release", (request, tx) =>
        {
            growth.ReleaseIdolCard(tx, request.IdolCardId);
            return null;
        });

        dispatcher.Map<IdolCardChangeSkinRequest>("/client.api.IdolCard/ChangeSkin", (request, tx) =>
        {
            growth.ChangeIdolCardSkin(tx, request.IdolCardId, request.IdolCardSkinId);
            return null;
        });
    }
}
