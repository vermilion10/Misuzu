using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.State;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public static class Interval
{
    private const int CardSlots = 4;
    private const int ChangeSlots = 2;
    private const int DrinkSlots = 2;
    private const int UpgradePrice = 100;
    private const int UpgradePriceStep = 25;
    private const int RerollPrice = 10;
    private const int StaminaRecoverValue = 2;
    private const int StaminaPrice = 10;

    public static string StepId(ProduceRun run) => $"interval-{ProduceLayouts.SharedContentId(run.Progress.ProduceId)}";

    public static void Start(ProduceRun run)
    {
        var p = run.Progress;
        foreach (var card in run.Deck.Where(c => c.Customizing))
        {
            card.Customizing = false;
            run.Transaction.Put(card);
        }
        p.IntervalCurrentProduceCardUpgradeCount = 0;
        p.IntervalRerollPrice = RerollPrice;
        run.Transaction.DeleteAll(UserTables.For<UserProduceProgressInterval>());
        Stock(run);
        run.Transaction.Put(new UserProduceProgressInterval { PositionNumber = 9, ResourceType = ProduceResourceType.CardUpgrade, Price = UpgradePrice, NextPrice = UpgradePrice + UpgradePriceStep });
        run.Transaction.Put(new UserProduceProgressInterval { PositionNumber = 10, ResourceType = ProduceResourceType.CardCustomize });
        run.Transaction.Put(new UserProduceProgressInterval { PositionNumber = 11, ResourceType = ProduceResourceType.Stamina, StaminaRecoverValue = StaminaRecoverValue, Price = StaminaPrice });
        p.InProgressStep = true;
    }

    public static void Reroll(ProduceRun run)
    {
        var p = run.Progress;
        if (p.ProducePoint < p.IntervalRerollPrice)
        {
            throw GameErrorException.Invalid($"P-points {p.ProducePoint} are below {p.IntervalRerollPrice}");
        }
        p.ProducePoint -= p.IntervalRerollPrice;
        foreach (var row in run.Transaction.All<UserProduceProgressInterval>().Where(r => r.PositionNumber <= CardSlots + ChangeSlots + DrinkSlots).ToList())
        {
            run.Transaction.Delete(row);
        }
        Stock(run);
    }

    public static (ProduceRewardResult? Provided, int BeforePoint, int AfterPoint, int BeforeStamina, int AfterStamina) Buy(ProduceRun run, int positionNumber, int number, string customizeId)
    {
        var p = run.Progress;
        var row = run.Transaction.All<UserProduceProgressInterval>().FirstOrDefault(r => r.PositionNumber == positionNumber)
            ?? throw GameErrorException.Invalid($"no interval item at {positionNumber}");
        if (row.Purchased)
        {
            throw GameErrorException.Invalid($"interval item {positionNumber} was already bought");
        }
        var beforePoint = p.ProducePoint;
        var beforeStamina = p.Stamina;
        ProduceRewardResult? provided = null;
        switch (row.ResourceType)
        {
            case ProduceResourceType.CardCustomize:
                Customize.Select(run, number, customizeId, run.Setting.StepIntervalCustomizeProduceCardCount);
                return (null, beforePoint, p.ProducePoint, beforeStamina, p.Stamina);
            case ProduceResourceType.Stamina:
            {
                var count = Math.Max(1, number);
                Pay(run, row.Price * count);
                run.ChangeStamina(row.StaminaRecoverValue * count);
                return (null, beforePoint, p.ProducePoint, beforeStamina, p.Stamina);
            }
            case ProduceResourceType.CardUpgrade:
            {
                if (p.IntervalCurrentProduceCardUpgradeCount >= Math.Max(1, run.Setting.StepIntervalUpgradeProduceCardCount))
                {
                    throw GameErrorException.Invalid("no more cards can be upgraded in this step");
                }
                var card = DeckCard(run, number);
                if (card.UpgradeCount >= 1 || run.Master.Find<Master.ProduceCard>(card.ProduceCardId, card.UpgradeCount + 1) is null)
                {
                    throw GameErrorException.Invalid($"{card.ProduceCardId} cannot be upgraded");
                }
                Pay(run, row.Price);
                card.UpgradeCount++;
                run.Transaction.Put(card);
                p.IntervalCurrentProduceCardUpgradeCount++;
                row.Price = row.NextPrice;
                row.NextPrice += UpgradePriceStep;
                run.Transaction.Put(row);
                return (null, beforePoint, p.ProducePoint, beforeStamina, p.Stamina);
            }
            case ProduceResourceType.CardChange:
            {
                var card = DeckCard(run, number);
                Pay(run, row.Price);
                card.Deleted = true;
                run.Transaction.Put(card);
                var added = run.AddCard(row.ResourceId, card.UpgradeCount, ProduceResourceOriginType.StepShop);
                provided = new ProduceRewardResult { ResourceType = ProduceResourceType.ProduceCard, ResourceId = added.ProduceCardId, ResourceLevel = added.UpgradeCount, Quantity = 1 };
                break;
            }
            case ProduceResourceType.ProduceDrink when p.ProduceDrinkIds.Count >= run.DrinkLimit:
                throw GameErrorException.Invalid($"drink slots are full ({p.ProduceDrinkIds.Count}/{run.DrinkLimit})");
            default:
                Pay(run, row.Price);
                provided = Choices.Grant(run, new UserProduceProgressEffect.Types.Reward { ResourceType = row.ResourceType, ResourceId = row.ResourceId, ResourceLevel = row.UpgradeCount, Quantity = 1 }, ProduceResourceOriginType.StepShop);
                break;
        }
        row.Purchased = true;
        run.Transaction.Put(row);
        return (provided, beforePoint, p.ProducePoint, beforeStamina, p.Stamina);
    }

    public static void End(ProduceRun run)
    {
        run.Transaction.DeleteAll(UserTables.For<UserProduceProgressInterval>());
        run.Progress.InProgressStep = false;
    }

    private static void Stock(ProduceRun run)
    {
        var cards = RewardPools.RandomCards(run, CardSlots + ChangeSlots, 3, 1000);
        var position = 1;
        foreach (var (card, index) in cards.Select((c, i) => (c, i)))
        {
            var change = index is 2 or 3;
            var rarity = run.Master.Find<Master.ProduceCard>(card.ResourceId, 0)?.Rarity ?? ProduceCardRarity.R;
            run.Transaction.Put(new UserProduceProgressInterval
            {
                PositionNumber = position++,
                ResourceType = change ? ProduceResourceType.CardChange : ProduceResourceType.ProduceCard,
                ResourceId = card.ResourceId,
                UpgradeCount = change ? 0 : 1,
                Price = rarity switch { ProduceCardRarity.Ssr => 80, ProduceCardRarity.Sr => 50, _ => 30 },
            });
        }
        foreach (var drink in RewardPools.RandomDrinks(run, DrinkSlots))
        {
            var rarity = run.Master.All<Master.ProduceDrink>().FirstOrDefault(d => d.Id == drink.ResourceId)?.Rarity;
            run.Transaction.Put(new UserProduceProgressInterval
            {
                PositionNumber = CardSlots + ChangeSlots + 1 + (position++ - CardSlots - ChangeSlots - 1),
                ResourceType = ProduceResourceType.ProduceDrink,
                ResourceId = drink.ResourceId,
                Price = rarity switch { ProduceDrinkRarity.Ssr => 100, ProduceDrinkRarity.Sr => 75, _ => 50 },
            });
        }
    }

    private static void Pay(ProduceRun run, int price)
    {
        var p = run.Progress;
        if (p.ProducePoint < price)
        {
            throw GameErrorException.Invalid($"P-points {p.ProducePoint} are below {price}");
        }
        p.ProducePoint -= price;
    }

    private static UserProduceProgressProduceCard DeckCard(ProduceRun run, int index)
    {
        var deck = run.ActiveDeck();
        return index >= 0 && index < deck.Count ? deck[index] : throw GameErrorException.Invalid($"no deck card at {index}");
    }
}
