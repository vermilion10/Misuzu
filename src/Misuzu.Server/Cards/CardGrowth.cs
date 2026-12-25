using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.State;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Cards;

public sealed class CardGrowth(MasterStore master)
{
    public void EnhanceSupportCard(UserTransaction tx, string supportCardId, int level)
    {
        tx.Track(MissionType.IncrementSupportCardLevelUpdateCount, 1);
        tx.MissionRefresh = true;
        var card = RequireSupportCard(tx, supportCardId);
        var definition = master.Get<Master.SupportCard>(supportCardId);
        var limit = master.All<Master.SupportCardLevelLimit>()
            .FirstOrDefault(l => l.Id == definition.SupportCardLevelLimitId && l.Rank == card.LevelLimitRank)?.LevelLimit ?? 0;
        if (level <= card.Level || level > limit)
        {
            throw GameErrorException.Invalid($"support card {supportCardId} level {card.Level} -> {level} (limit {limit})");
        }
        var exp = master.All<Master.SupportCardLevel>().Where(l => l.Id == definition.SupportCardLevelId).ToDictionary(l => l.Level, l => l.TotalExp);
        if (!exp.TryGetValue(level, out var target) || !exp.TryGetValue(card.Level, out var current))
        {
            throw GameErrorException.Invalid($"support card {supportCardId} has no level {level}");
        }
        Inventory.Consume(tx, "item-support_card_enhance_point", target - current);
        card.Level = level;
        tx.Put(card);
    }

    public void UpgradeSupportCardLimit(UserTransaction tx, string supportCardId, SupportCardLevelLimitRank afterRank)
    {
        tx.Track(MissionType.IncrementSupportCardLevelLimitRankUpdateCount, 1);
        tx.MissionRefresh = true;
        var card = RequireSupportCard(tx, supportCardId);
        var definition = master.Get<Master.SupportCard>(supportCardId);
        var steps = (int)afterRank - (int)card.LevelLimitRank;
        var exists = master.All<Master.SupportCardLevelLimit>().Any(l => l.Id == definition.SupportCardLevelLimitId && l.Rank == afterRank);
        if (steps <= 0 || !exists || card.StockQuantity < steps)
        {
            throw GameErrorException.Invalid($"support card {supportCardId} limit {card.LevelLimitRank} -> {afterRank} with {card.StockQuantity} stock");
        }
        card.StockQuantity -= steps;
        card.LevelLimitRank = afterRank;
        tx.Put(card);
    }

    public void ExchangeSupportCards(UserTransaction tx, IEnumerable<SupportCardExchangeRequest.Types.Parameter> parameters)
    {
        foreach (var parameter in parameters)
        {
            var card = RequireSupportCard(tx, parameter.SupportCardId);
            var reward = master.Get<Master.SupportCard>(parameter.SupportCardId).ExchangeReward;
            if (parameter.Quantity <= 0 || card.StockQuantity < parameter.Quantity || reward is null)
            {
                throw GameErrorException.Invalid($"exchange {parameter.Quantity} of {parameter.SupportCardId} with {card.StockQuantity} stock");
            }
            card.StockQuantity -= parameter.Quantity;
            tx.Put(card);
            Grants.Resource(tx, reward.ResourceType, reward.ResourceId, reward.Quantity * parameter.Quantity);
        }
    }

    public void UpgradeIdolCardLimit(UserTransaction tx, string idolCardId, IdolCardLevelLimitRank afterRank)
    {
        tx.Track(MissionType.IncrementIdolCardLevelLimitRankUpdateCount, 1);
        tx.MissionRefresh = true;
        var card = RequireIdolCard(tx, idolCardId);
        var definition = master.Get<Master.IdolCard>(idolCardId);
        var ranks = master.All<Master.IdolCardLevelLimit>()
            .Where(l => l.Id == definition.IdolCardLevelLimitId && l.Rank > card.LevelLimitRank && l.Rank <= afterRank)
            .ToList();
        if (afterRank <= card.LevelLimitRank || ranks.Count != (int)afterRank - (int)card.LevelLimitRank)
        {
            throw GameErrorException.Invalid($"idol card {idolCardId} limit {card.LevelLimitRank} -> {afterRank}");
        }
        foreach (var rank in ranks)
        {
            ConsumeSet(tx, rank.ConsumptionSetId);
        }
        card.LevelLimitRank = afterRank;
        tx.Put(card);
    }

    public void UpgradeIdolCardPotential(UserTransaction tx, string idolCardId, IdolCardPotentialRank afterRank)
    {
        tx.Track(MissionType.IncrementIdolCardPotentialRankUpdateCount, 1);
        tx.MissionRefresh = true;
        var card = RequireIdolCard(tx, idolCardId);
        var definition = master.Get<Master.IdolCard>(idolCardId);
        var ranks = master.All<Master.IdolCardPotential>()
            .Where(p => p.Id == definition.IdolCardPotentialId && p.Rank > card.PotentialRank && p.Rank <= afterRank)
            .ToList();
        if (afterRank <= card.PotentialRank || ranks.Count != (int)afterRank - (int)card.PotentialRank)
        {
            throw GameErrorException.Invalid($"idol card {idolCardId} potential {card.PotentialRank} -> {afterRank}");
        }
        Inventory.Consume(tx, PieceItem(idolCardId), ranks.Sum(r => (long)r.ConsumptionPiece));
        card.PotentialRank = afterRank;
        tx.Put(card);
    }

    public void UpgradePrimaStella(UserTransaction tx, string idolCardId)
    {
        var card = RequireIdolCard(tx, idolCardId);
        var definition = master.Get<Master.IdolCard>(idolCardId);
        var setting = master.All<Master.Setting>().First();
        var bond = tx.All<UserDearnessStory>().Where(s => s.CharacterId == definition.CharacterId && s.Read).Select(s => s.DearnessLevel).DefaultIfEmpty(0).Max();
        if (definition.PrimaStellaConsumptionSetId.Length == 0 || card.PrimaStellaUpgradedTime > 0 || (int)card.LevelLimitRank < (int)setting.IdolCardPrimaStellaLevelLimitRank || bond < setting.IdolCardPrimaStellaDearnessLevel)
        {
            throw GameErrorException.Invalid($"idol card {idolCardId} cannot be upgraded (limit {card.LevelLimitRank}, bond {bond})");
        }
        ConsumeSet(tx, definition.PrimaStellaConsumptionSetId);
        card.PrimaStellaUpgradedTime = tx.Now.ToUnixTimeMilliseconds();
        tx.Put(card);
        tx.MissionRefresh = true;
    }

    public void ReleaseIdolCard(UserTransaction tx, string idolCardId)
    {
        tx.MissionRefresh = true;
        if (tx.Find<UserIdolCard>(idolCardId) is not null)
        {
            throw GameErrorException.Invalid($"idol card {idolCardId} is already owned");
        }
        var definition = master.Get<Master.IdolCard>(idolCardId);
        var piece = master.Find<Master.IdolCardPiece>(idolCardId) ?? throw GameErrorException.Invalid($"idol card {idolCardId} cannot be released from pieces");
        Inventory.Consume(tx, piece.ItemId, piece.ReleaseConsumptionQuantity);
        tx.Put(new UserIdolCard
        {
            IdolCardId = idolCardId,
            IdolCardSkinId = definition.OriginalIdolCardSkinId,
            CreatedTime = tx.Now.ToUnixTimeMilliseconds(),
        });
        if (tx.Find<UserIdolCardSkin>(definition.OriginalIdolCardSkinId) is null)
        {
            tx.Put(new UserIdolCardSkin { IdolCardSkinId = definition.OriginalIdolCardSkinId });
        }
    }

    public void ChangeIdolCardSkin(UserTransaction tx, string idolCardId, string idolCardSkinId)
    {
        var card = RequireIdolCard(tx, idolCardId);
        var skin = master.Find<Master.IdolCardSkin>(idolCardSkinId);
        if (skin is null || skin.IdolCardId != idolCardId || tx.Find<UserIdolCardSkin>(idolCardSkinId) is null)
        {
            throw GameErrorException.Invalid($"idol card {idolCardId} cannot use skin {idolCardSkinId}");
        }
        card.IdolCardSkinId = idolCardSkinId;
        tx.Put(card);
    }

    private string PieceItem(string idolCardId)
    {
        return master.Find<Master.IdolCardPiece>(idolCardId)?.ItemId ?? "item-piece-idol_" + idolCardId["i_card-".Length..];
    }

    private void ConsumeSet(UserTransaction tx, string consumptionSetId)
    {
        foreach (var cost in master.All<Master.ConsumptionSet>().Where(c => c.Id == consumptionSetId))
        {
            if (cost.ResourceType != ResourceType.Item)
            {
                throw GameErrorException.Invalid($"consumption set {consumptionSetId} costs {cost.ResourceType}");
            }
            Inventory.Consume(tx, cost.ResourceId, cost.Quantity);
        }
    }

    private static UserSupportCard RequireSupportCard(UserTransaction tx, string supportCardId)
    {
        return tx.Find<UserSupportCard>(supportCardId) ?? throw GameErrorException.NotFound($"support card {supportCardId}");
    }

    private static UserIdolCard RequireIdolCard(UserTransaction tx, string idolCardId)
    {
        return tx.Find<UserIdolCard>(idolCardId) ?? throw GameErrorException.NotFound($"idol card {idolCardId}");
    }
}
