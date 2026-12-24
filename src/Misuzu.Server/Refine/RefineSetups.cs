using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Refine;

public static class RefineSetups
{
    private const int CardSlots = 4;
    private const int DrinkSlots = 4;
    private const int CustomizeQuantity = 3;
    private const int StaminaPrice = 5;
    private const int StaminaQuantity = 2;
    private const int MaxStaminaQuantity = 5;
    private const string UpgradeCounter = "upgrade";
    private const string DeleteCounter = "delete";
    private const string CustomizeCounter = "customize";

    public static void Start(RefineRun run)
    {
        run.Require(RefineProgressStatusType.SectionStepStart);
        RequireStep(run);
        run.DeleteRows<UserRefineProgressSetup>();
        Stock(run);
        run.Progress.SetupRerollPrice = Cost(run, $"refine_step_setup_cost-reroll-{run.Key}", 1);
        run.Progress.StatusType = RefineProgressStatusType.SectionStepEnd;
    }

    public static void Reroll(RefineRun run)
    {
        RequireOpen(run);
        run.Spend(run.Progress.SetupRerollPrice);
        run.Track(MissionType.IncrementRefineUseProducePoint, run.Progress.SetupRerollPrice);
        Stock(run);
    }

    public static void End(RefineRun run)
    {
        RequireOpen(run);
        run.DeleteRows<UserRefineProgressSetup>();
        run.Progress.StatusType = RefineProgressStatusType.SectionStepSelect;
        run.Progress.SectionStepNumber++;
    }

    public static void Buy(RefineRun run, RefineStepSetupBuyRequest request, RefineStepSetupBuyResponse response)
    {
        RequireOpen(run);
        var p = run.Progress;
        var row = Row(run, request.Number);
        var count = row.ResourceType == ProduceResourceType.Stamina ? Math.Max(1, request.BuyCount) : 1;
        if (request.BuyCount < 0 || (long)row.Price * count > p.ProducePoint)
        {
            throw GameErrorException.Invalid($"refine setup {request.Number} x{request.BuyCount} costs more than {p.ProducePoint}");
        }
        var price = row.Price * count;
        response.BeforeProducePoint = p.ProducePoint;
        run.Spend(price);
        response.AfterProducePoint = p.ProducePoint;
        switch (row.ResourceType)
        {
            case ProduceResourceType.CardChange:
            {
                run.DeleteCard(run.DeckCard(request.DeckProduceCardIndex));
                var card = new ProduceCard { Id = row.RewardResult.ResourceId, UpgradeCount = row.RewardResult.ResourceLevel };
                card.Customizes.AddRange(row.RewardResult.Customizes);
                run.AddCard(card);
                break;
            }
            case ProduceResourceType.ProduceDrink:
                response.RewardResults.Add(run.Grant(row.RewardResult) ?? throw GameErrorException.Invalid("refine drink slots are full"));
                break;
            case ProduceResourceType.CardUpgrade:
            {
                var card = run.DeckCard(request.DeckProduceCardIndex);
                if (!run.CanUpgrade(card))
                {
                    throw GameErrorException.Invalid($"{card.ProduceCardId} +{card.UpgradeCount} cannot be upgraded");
                }
                card.UpgradeCount++;
                run.Transaction.Put(card);
                run.SetCounter(UpgradeCounter, run.Counter(UpgradeCounter) + 1);
                break;
            }
            case ProduceResourceType.CardDelete:
                if (run.Deck().Count <= 1)
                {
                    throw GameErrorException.Invalid("the last refine card cannot be deleted");
                }
                run.DeleteCard(run.DeckCard(request.DeckProduceCardIndex));
                run.SetCounter(DeleteCounter, run.Counter(DeleteCounter) + 1);
                break;
            case ProduceResourceType.Stamina:
                if (p.Stamina >= p.MaxStamina)
                {
                    throw GameErrorException.Invalid("refine stamina is already full");
                }
                response.BeforeStamina = p.Stamina;
                p.Stamina = (int)Math.Min(p.MaxStamina, p.Stamina + (long)row.RewardResult.Quantity * count);
                response.AfterStamina = p.Stamina;
                break;
            case ProduceResourceType.MaxStamina:
                response.BeforeMaxStamina = p.MaxStamina;
                response.BeforeStamina = p.Stamina;
                p.MaxStamina += row.RewardResult.Quantity;
                p.Stamina += row.RewardResult.Quantity;
                response.AfterMaxStamina = p.MaxStamina;
                response.AfterStamina = p.Stamina;
                break;
            default:
                throw GameErrorException.Invalid($"refine setup {request.Number} cannot be bought");
        }
        if (row.ResourceType != ProduceResourceType.Stamina)
        {
            row.Purchased = true;
            run.Transaction.Put(row);
        }
        run.Track(MissionType.IncrementRefineUseProducePoint, price);
    }

    public static (int Before, int After) Customize(RefineRun run, RefineStepSetupCustomizeRequest request)
    {
        RequireOpen(run);
        var row = Row(run, request.Number);
        if (row.ResourceType != ProduceResourceType.CardCustomize || run.Counter(CustomizeCounter) >= row.RewardResult.Quantity)
        {
            throw GameErrorException.Invalid($"no refine customize left at {request.Number}");
        }
        var card = run.DeckCard(request.DeckProduceCardIndex);
        var choices = run.Master.Find<Master.RefineProduceCardCustomizeGroup>(run.Progress.RefineProduceCardCustomizeGroupId, card.ProduceCardId)?.ProduceCardCustomizeIds;
        if (choices is null || !choices.Contains(request.ProduceCardCustomizeId) || card.FreeCustomizes.Any(c => c.Id == request.ProduceCardCustomizeId))
        {
            throw GameErrorException.Invalid($"{request.ProduceCardCustomizeId} does not apply to {card.ProduceCardId}");
        }
        var price = Cost(run, run.Setting.CustomizeRefineStepSetupCostID, card.FreeCustomizes.Count(c => choices.Contains(c.Id)) + 1);
        var before = run.Progress.ProducePoint;
        run.Spend(price);
        card.FreeCustomizes.Add(new ProduceCardCustomize { Id = request.ProduceCardCustomizeId, CustomizeCount = 1 });
        card.Customizing = true;
        run.Transaction.Put(card);
        run.SetCounter(CustomizeCounter, run.Counter(CustomizeCounter) + 1);
        run.Track(MissionType.IncrementRefineCustomizeProduceCardCount, 1);
        run.Track(MissionType.IncrementRefineUseProducePoint, price);
        return (before, run.Progress.ProducePoint);
    }

    public static void ResetCounters(RefineRun run)
    {
        run.SetCounter(UpgradeCounter, 0);
        run.SetCounter(DeleteCounter, 0);
        run.SetCounter(CustomizeCounter, 0);
    }

    private static void Stock(RefineRun run)
    {
        run.SetCounter(CustomizeCounter, 0);
        foreach (var card in run.Cards.Where(c => c.Customizing))
        {
            card.Customizing = false;
            run.Transaction.Put(card);
        }
        var number = 1;
        var shown = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < CardSlots; i++)
        {
            var kind = i == 0
                ? run.Random.Next(3) == 0 ? RefineRewardKind.CardSr : RefineRewardKind.CardSsr
                : run.Random.Next(9) < 5 ? RefineRewardKind.CardR : RefineRewardKind.CardSr;
            var reward = RefineRewards.Reward(run, ProduceResourceType.CardChange, RefineRewards.Draw(run, kind, shown).ResourceId);
            Put(run, number++, reward, CardPrice(run, reward.ResourceId));
        }
        var drinks = RefineRewards.Drinks(run, ProduceDrinkRarity.R, ProduceDrinkRarity.Sr).OrderBy(_ => run.Random.Next()).Take(DrinkSlots - 1)
            .Concat(RefineRewards.Drinks(run, ProduceDrinkRarity.Ssr).OrderBy(_ => run.Random.Next()).Take(1));
        foreach (var id in drinks)
        {
            Put(run, number++, RefineRewards.Reward(run, ProduceResourceType.ProduceDrink, id), DrinkPrice(run, id));
        }
        number = CardSlots + DrinkSlots + 1;
        PutCounted(run, number++, ProduceResourceType.CardUpgrade, 0, $"refine_step_setup_cost-upgrade-{run.Key}", run.Counter(UpgradeCounter) + 1);
        PutCounted(run, number++, ProduceResourceType.CardDelete, 0, $"refine_step_setup_cost-delete-{run.Key}", run.Counter(DeleteCounter) + 1);
        Put(run, number++, new ProduceRewardResult { ResourceType = ProduceResourceType.CardCustomize, Quantity = CustomizeQuantity }, 0);
        Put(run, number++, new ProduceRewardResult { ResourceType = ProduceResourceType.Stamina, Quantity = StaminaQuantity }, StaminaPrice);
        PutCounted(run, number, ProduceResourceType.MaxStamina, MaxStaminaQuantity, $"refine_step_setup_cost-maxstamina-{run.Key}", 1);
    }

    private static void PutCounted(RefineRun run, int number, ProduceResourceType type, int quantity, string costId, int count)
    {
        Put(run, number, new ProduceRewardResult { ResourceType = type, Quantity = quantity }, Cost(run, costId, count), Cost(run, costId, count + 1));
    }

    private static void Put(RefineRun run, int number, ProduceRewardResult reward, int price, int nextPrice = 0)
    {
        run.Transaction.Put(new UserRefineProgressSetup { Number = number, ResourceType = reward.ResourceType, RewardResult = reward, Price = price, NextPrice = nextPrice });
    }

    private static int Cost(RefineRun run, string costId, int count)
    {
        var rows = run.Master.All<Master.RefineStepSetupCost>().Where(c => c.Id == costId).OrderBy(c => c.Count).ToList();
        return rows.Count == 0 ? throw GameErrorException.NotFound(costId) : (rows.FirstOrDefault(c => c.Count == count) ?? rows[^1]).Price;
    }

    private static int CardPrice(RefineRun run, string id) => run.Master.Find<Master.ProduceCard>(id, 0)?.Rarity switch
    {
        ProduceCardRarity.Ssr => 60,
        ProduceCardRarity.Sr => 30,
        _ => 15,
    };

    private static int DrinkPrice(RefineRun run, string id) => run.Master.Find<Master.ProduceDrink>(id)?.Rarity switch
    {
        ProduceDrinkRarity.Ssr => 100,
        ProduceDrinkRarity.Sr => 70,
        _ => 40,
    };

    private static UserRefineProgressSetup Row(RefineRun run, int number)
    {
        var row = run.Transaction.Find<UserRefineProgressSetup>(number) ?? throw GameErrorException.Invalid($"no refine setup {number}");
        return row.Purchased ? throw GameErrorException.Invalid($"refine setup {number} was already bought") : row;
    }

    private static void RequireStep(RefineRun run)
    {
        if (run.Step.SelectedStepType != RefineStepType.Setup)
        {
            throw GameErrorException.Invalid($"refine setup call during {run.Step.SelectedStepType}");
        }
    }

    private static void RequireOpen(RefineRun run)
    {
        run.Require(RefineProgressStatusType.SectionStepEnd);
        RequireStep(run);
    }
}
