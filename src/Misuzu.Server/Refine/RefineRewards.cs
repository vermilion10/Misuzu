using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Refine;

public enum RefineRewardKind
{
    CardR,
    CardSr,
    CardSsr,
    RefineCardR,
    RefineCardSr,
    ItemR,
    ItemSr,
    SubItem,
    DrinkR,
    DrinkSr,
    DrinkSsr,
}

public static class RefineRewards
{
    private const string ExamTokenCardId = "p_card-01-ref-1_099";

    public static ProduceRewardResult Draw(RefineRun run, RefineRewardKind kind, HashSet<string> shown)
    {
        var pool = Pool(run, kind).Where(id => !shown.Contains(id)).ToList();
        var type = Type(kind);
        if (pool.Count == 0)
        {
            type = ProduceResourceType.ProduceCard;
            pool = Pool(run, RefineRewardKind.CardR).Where(id => !shown.Contains(id)).ToList();
        }
        if (pool.Count == 0)
        {
            pool = Pool(run, RefineRewardKind.CardR);
        }
        if (pool.Count == 0)
        {
            throw GameErrorException.Invalid($"no refine reward for {kind}");
        }
        var id = run.Pick(pool);
        shown.Add(id);
        return Reward(run, type, id);
    }

    public static ProduceRewardResult Reward(RefineRun run, ProduceResourceType type, string id)
    {
        var reward = new ProduceRewardResult { ResourceType = type, ResourceId = id, Quantity = 1 };
        if (type is ProduceResourceType.ProduceCard or ProduceResourceType.CardChange && run.Progress.VariantProduceCards.FirstOrDefault(c => c.Id == id) is { } variant)
        {
            reward.ResourceLevel = variant.UpgradeCount;
            reward.Customizes.AddRange(variant.Customizes);
        }
        return reward;
    }

    public static List<string> Drinks(RefineRun run, params ProduceDrinkRarity[] rarities)
    {
        return run.Season.RefineProduceDrinkIds.Where(id => run.Master.Find<Master.ProduceDrink>(id) is { } drink && rarities.Contains(drink.Rarity)).ToList();
    }

    private static ProduceResourceType Type(RefineRewardKind kind) => kind switch
    {
        RefineRewardKind.ItemR or RefineRewardKind.ItemSr or RefineRewardKind.SubItem => ProduceResourceType.ProduceItem,
        RefineRewardKind.DrinkR or RefineRewardKind.DrinkSr or RefineRewardKind.DrinkSsr => ProduceResourceType.ProduceDrink,
        _ => ProduceResourceType.ProduceCard,
    };

    private static List<string> Pool(RefineRun run, RefineRewardKind kind) => kind switch
    {
        RefineRewardKind.CardR => Cards(run, ProduceCardRarity.R),
        RefineRewardKind.CardSr => Cards(run, ProduceCardRarity.Sr),
        RefineRewardKind.CardSsr => Cards(run, ProduceCardRarity.Ssr),
        RefineRewardKind.RefineCardR => RefineCards(run, ProduceCardRarity.R),
        RefineRewardKind.RefineCardSr => RefineCards(run, ProduceCardRarity.Sr),
        RefineRewardKind.ItemR => Items(run, ProduceItemRarity.R),
        RefineRewardKind.ItemSr => Items(run, ProduceItemRarity.Sr),
        RefineRewardKind.SubItem => run.Progress.SubMemoryProduceItemIds.Where(id => !Owns(run, id)).ToList(),
        RefineRewardKind.DrinkR => Drinks(run, ProduceDrinkRarity.R),
        RefineRewardKind.DrinkSr => Drinks(run, ProduceDrinkRarity.Sr),
        RefineRewardKind.DrinkSsr => Drinks(run, ProduceDrinkRarity.Ssr),
        _ => [],
    };

    public static List<string> Cards(RefineRun run, ProduceCardRarity rarity)
    {
        var conversions = run.Transaction.All<UserProduceCardConversion>().Where(c => c.Enable).GroupBy(c => c.BeforeProduceCardId).ToDictionary(g => g.Key, g => g.First().AfterProduceCardId, StringComparer.Ordinal);
        var deck = run.Deck().Select(c => c.ProduceCardId).ToHashSet(StringComparer.Ordinal);
        return run.Master.All<Master.ProduceCard>()
            .Where(c => c.UpgradeCount == 0 && c.Rarity == rarity && (c.PlanType == ProducePlanType.Common || c.PlanType == run.Season.PlanType))
            .Where(c => c.Category is ProduceCardCategory.ActiveSkill or ProduceCardCategory.MentalSkill)
            .Where(c => !c.LibraryHidden && !c.IsLimited && !c.IsConversion && !c.IsInitial && !c.IsRestrict && !c.IsRefine)
            .Where(c => c.OriginIdolCardId.Length == 0 && c.OriginSupportCardId.Length == 0 && c.OriginCharacterId.Length == 0 && c.OriginPrimaStellaIdolCardId.Length == 0)
            .Where(c => !run.Season.ExcludeProduceCardIds.Contains(c.Id))
            .Select(c => conversions.GetValueOrDefault(c.Id, c.Id))
            .Where(id => !run.Season.ExcludeProduceCardIds.Contains(id))
            .Where(id => !deck.Contains(id) || run.Master.Find<Master.ProduceCard>(id, 0)?.NoDeckDuplication != true)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    private static List<string> RefineCards(RefineRun run, ProduceCardRarity rarity)
    {
        return run.Season.RefineProduceCardIds.Where(id => id != ExamTokenCardId && run.Master.Find<Master.ProduceCard>(id, 0)?.Rarity == rarity).ToList();
    }

    private static List<string> Items(RefineRun run, ProduceItemRarity rarity)
    {
        return run.Season.RefineProduceItemIds.Where(id => !Owns(run, id) && run.Master.Find<Master.ProduceItem>(id)?.Rarity == rarity).ToList();
    }

    private static bool Owns(RefineRun run, string itemId) => run.Progress.ProduceItems.Any(i => i.ProduceItemId == itemId);
}
