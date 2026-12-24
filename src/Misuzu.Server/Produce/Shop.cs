using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.State;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public static class Shop
{
    private const int CardSlots = 4;
    private const int DrinkSlots = 4;
    private const int ServicePrice = 100;
    private const int ServicePriceStep = 25;
    private const int DiscountPermil = 300;
    private const int DiscountChancePermil = 230;
    private const int CardUpgradePermil = 700;

    public static void Prepare(ProduceRun run)
    {
        var layout = ProduceLayouts.For(run.Progress.ProduceId);
        var slot = layout is null ? 1 : layout.Take(run.Progress.StepNumber).Count(w => w.Steps.Contains(ProduceStepType.Shop));
        run.Progress.StepId = FirstStar.Is(run) ? FirstStar.ShopId(run) : Hif.Is(run) ? Hif.ShopId(run) : $"shop-{ProduceLayouts.SharedContentId(run.Progress.ProduceId)}-{slot:00}";
    }

    public static void Start(ProduceRun run)
    {
        run.Transaction.DeleteAll(UserTables.For<UserProduceProgressShop>());
        var position = StockGoods(run);
        var p = run.Progress;
        var upgrade = p.ShopProduceCardUpgradePrice > 0 ? p.ShopProduceCardUpgradePrice : ServicePrice;
        var delete = p.ShopProduceCardDeletePrice > 0 ? p.ShopProduceCardDeletePrice : ServicePrice;
        Put(run, new UserProduceProgressShop { PositionNumber = position++, ResourceType = ProduceResourceType.CardUpgrade, Price = upgrade, NextPrice = upgrade + ServicePriceStep }, false);
        Put(run, new UserProduceProgressShop { PositionNumber = position, ResourceType = ProduceResourceType.CardDelete, Price = delete, NextPrice = delete + ServicePriceStep }, false);
        p.InProgressStep = true;
    }

    public static void Reroll(ProduceRun run)
    {
        var p = run.Progress;
        if (run.Progress.StepType != ProduceStepType.Shop || !p.InProgressStep)
        {
            throw GameErrorException.Invalid($"shop reroll during {p.StepType}");
        }
        if (p.ShopRemainRerollCount <= 0)
        {
            throw GameErrorException.Invalid("no shop rerolls left");
        }
        foreach (var row in run.Transaction.All<UserProduceProgressShop>().Where(r => r.ResourceType is ProduceResourceType.ProduceCard or ProduceResourceType.ProduceDrink).ToList())
        {
            run.Transaction.Delete(row);
        }
        StockGoods(run);
        p.ShopRemainRerollCount--;
    }

    private static int StockGoods(ProduceRun run)
    {
        var period = Business.Period(run);
        var position = 1;
        var rushCard = RushRun.ShopCard(run);
        var rushDrink = RushRun.ShopDrink(run);
        if (rushCard is not null)
        {
            var row = new UserProduceProgressShop { PositionNumber = position++, ResourceType = ProduceResourceType.ProduceCard, ResourceId = rushCard, Price = CardPrice(run, rushCard, 0), DiscountPermil = DiscountPermil, HighScoreReward = true };
            row.EffectResourceDiscountPermils.AddRange(CardDiscounts(run, rushCard, 0));
            Put(run, row, false);
        }
        foreach (var card in RewardPools.RandomCards(run, CardSlots - (rushCard is null ? 0 : 1), period, CardUpgradePermil))
        {
            var row = new UserProduceProgressShop { PositionNumber = position++, ResourceType = ProduceResourceType.ProduceCard, ResourceId = card.ResourceId, UpgradeCount = card.ResourceLevel, Price = CardPrice(run, card.ResourceId, card.ResourceLevel) };
            row.EffectResourceDiscountPermils.AddRange(CardDiscounts(run, card.ResourceId, card.ResourceLevel));
            Put(run, row, true);
        }
        if (rushDrink is not null)
        {
            Put(run, new UserProduceProgressShop { PositionNumber = position++, ResourceType = ProduceResourceType.ProduceDrink, ResourceId = rushDrink, Price = DrinkPrice(run, rushDrink), DiscountPermil = DiscountPermil, HighScoreReward = true }, false);
        }
        foreach (var drink in RewardPools.RandomDrinks(run, DrinkSlots + 1).Where(d => d.ResourceId != rushDrink).Take(DrinkSlots - (rushDrink is null ? 0 : 1)))
        {
            Put(run, new UserProduceProgressShop { PositionNumber = position++, ResourceType = ProduceResourceType.ProduceDrink, ResourceId = drink.ResourceId, Price = DrinkPrice(run, drink.ResourceId) }, true);
        }
        return position;
    }

    public static (ProduceRewardResult? Provided, int Before, int After) Buy(ProduceRun run, int positionNumber, int deckIndex)
    {
        var p = run.Progress;
        var row = run.Transaction.All<UserProduceProgressShop>().FirstOrDefault(r => r.PositionNumber == positionNumber)
            ?? throw GameErrorException.Invalid($"no shop item at {positionNumber}");
        if (row.Purchased)
        {
            throw GameErrorException.Invalid($"shop item {positionNumber} was already bought");
        }
        if (row.ResourceType == ProduceResourceType.ProduceDrink && p.ProduceDrinkIds.Count >= run.DrinkLimit)
        {
            throw GameErrorException.Invalid($"drink slots are full ({p.ProduceDrinkIds.Count}/{run.DrinkLimit})");
        }
        var price = row.Price * (1000 - row.DiscountPermil) / 1000;
        foreach (var permil in row.EffectResourceDiscountPermils)
        {
            price = price * (1000 - permil) / 1000;
        }
        if (p.ProducePoint < price)
        {
            throw GameErrorException.Invalid($"P-points {p.ProducePoint} are below {price}");
        }
        var before = p.ProducePoint;
        p.ProducePoint -= price;
        row.Purchased = true;
        run.Transaction.Put(row);
        ProduceRewardResult? provided = null;
        switch (row.ResourceType)
        {
            case ProduceResourceType.ProduceCard:
            case ProduceResourceType.ProduceDrink:
                provided = Choices.Grant(run, new UserProduceProgressEffect.Types.Reward { ResourceType = row.ResourceType, ResourceId = row.ResourceId, ResourceLevel = row.UpgradeCount, Quantity = 1 }, ProduceResourceOriginType.StepShop);
                break;
            case ProduceResourceType.CardUpgrade:
            {
                var card = DeckCard(run, deckIndex);
                if (card.UpgradeCount >= 1 || run.Master.Find<Master.ProduceCard>(card.ProduceCardId, card.UpgradeCount + 1) is null)
                {
                    throw GameErrorException.Invalid($"{card.ProduceCardId} cannot be upgraded");
                }
                run.UpgradeCard(card);
                p.ShopProduceCardUpgradePrice = row.NextPrice;
                break;
            }
            case ProduceResourceType.CardDelete:
            {
                var card = DeckCard(run, deckIndex);
                run.DeleteCard(card);
                p.ShopProduceCardDeletePrice = row.NextPrice;
                break;
            }
        }
        return (provided, before, p.ProducePoint);
    }

    private static UserProduceProgressProduceCard DeckCard(ProduceRun run, int index)
    {
        var deck = run.ActiveDeck();
        return index >= 0 && index < deck.Count ? deck[index] : throw GameErrorException.Invalid($"no deck card at {index}");
    }

    private static void Put(ProduceRun run, UserProduceProgressShop row, bool discountable)
    {
        if (discountable && run.Chance(DiscountChancePermil))
        {
            row.DiscountPermil = DiscountPermil;
        }
        run.Transaction.Put(row);
    }

    private const string DiscountTable = "ProduceShopDiscount";

    public static void AddDiscount(ProduceRun run, string searchId, int permil, bool permanent)
    {
        var search = searchId.Length > 0 ? searchId : "p_card_search-deck_all";
        if (permanent)
        {
            var stored = run.Transaction.FindLocal<UserProduceProgress.Types.ShopProduceCardDiscount>(DiscountTable, search) ?? new UserProduceProgress.Types.ShopProduceCardDiscount { ProduceCardSearchId = search };
            stored.Permils.Add(permil);
            run.Transaction.PutLocal(DiscountTable, stored, search);
            return;
        }
        var entry = run.Progress.ShopProduceCardDiscounts.FirstOrDefault(d => d.ProduceCardSearchId == search);
        if (entry is null)
        {
            entry = new UserProduceProgress.Types.ShopProduceCardDiscount { ProduceCardSearchId = search };
            run.Progress.ShopProduceCardDiscounts.Add(entry);
        }
        entry.Permils.Add(permil);
    }

    public static void ClearDiscounts(ProduceRun run) => run.Progress.ShopProduceCardDiscounts.Clear();

    private static IEnumerable<int> CardDiscounts(ProduceRun run, string id, int upgrade)
    {
        var card = run.Master.Find<Master.ProduceCard>(id, upgrade);
        var permanent = run.Transaction.FindLocal<UserProduceProgress.Types.ShopProduceCardDiscount>(DiscountTable, "p_card_search-deck_all");
        var entries = run.Progress.ShopProduceCardDiscounts.Concat(permanent is null ? [] : [permanent]);
        foreach (var entry in entries)
        {
            if (card is not null && entry.ProduceCardSearchId != "p_card_search-deck_all" && !CardSearch.Matches(run, entry.ProduceCardSearchId, card))
            {
                continue;
            }
            foreach (var permil in entry.Permils)
            {
                yield return permil;
            }
        }
    }

    private static int CardPrice(ProduceRun run, string id, int upgrade)
    {
        var rarity = run.Master.Find<Master.ProduceCard>(id, 0)?.Rarity ?? ProduceCardRarity.R;
        return (rarity, upgrade > 0) switch
        {
            (ProduceCardRarity.Ssr, true) => 150,
            (ProduceCardRarity.Ssr, false) => 100,
            (ProduceCardRarity.Sr, true) => 110,
            (ProduceCardRarity.Sr, false) => 50,
            (_, true) => 100,
            _ => 40,
        };
    }

    private static int DrinkPrice(ProduceRun run, string id)
    {
        return run.Master.All<Master.ProduceDrink>().FirstOrDefault(d => d.Id == id)?.Rarity switch
        {
            ProduceDrinkRarity.Ssr => 100,
            ProduceDrinkRarity.Sr => 75,
            _ => 50,
        };
    }
}
