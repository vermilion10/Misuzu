using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public static class Customize
{
    public static void Start(ProduceRun run)
    {
        foreach (var card in run.Deck.Where(c => c.Customizing))
        {
            card.Customizing = false;
            run.Transaction.Put(card);
        }
        run.Progress.InProgressStep = true;
    }

    public static (int Before, int After) Select(ProduceRun run, int deckIndex, string customizeId, int? cardLimit = null)
    {
        var p = run.Progress;
        var deck = run.ActiveDeck();
        if (deckIndex < 0 || deckIndex >= deck.Count)
        {
            throw GameErrorException.Invalid($"no deck card at {deckIndex}");
        }
        var card = deck[deckIndex];
        var cardMaster = run.Master.Find<Master.ProduceCard>(card.ProduceCardId, card.UpgradeCount)
            ?? throw GameErrorException.NotFound(card.ProduceCardId);
        if (!cardMaster.ProduceCardCustomizeIds.Contains(customizeId))
        {
            throw GameErrorException.Invalid($"{customizeId} does not apply to {card.ProduceCardId}");
        }
        var limit = cardLimit ?? run.Setting.CustomizeProduceCardCount + p.CustomizeAdditionalProduceCardCount;
        if (!card.Customizing && deck.Count(c => c.Customizing) >= Math.Max(1, limit))
        {
            throw GameErrorException.Invalid("no more cards can be customized in this step");
        }
        if (cardMaster.MaxCustomizeCount > 0 && card.Customizes.Sum(c => c.CustomizeCount) >= cardMaster.MaxCustomizeCount)
        {
            throw GameErrorException.Invalid($"{card.ProduceCardId} is fully customized");
        }
        var existing = card.Customizes.FirstOrDefault(c => c.Id == customizeId);
        var count = (existing?.CustomizeCount ?? 0) + 1;
        var step = run.Master.All<Master.ProduceCardCustomize>().FirstOrDefault(c => c.Id == customizeId && c.CustomizeCount == count)
            ?? throw GameErrorException.Invalid($"{customizeId} has no level {count}");
        var discount = p.CustomizeDiscountPermils.Sum();
        var price = step.ProducePoint * Math.Max(0, 1000 - discount) / 1000;
        if (p.ProducePoint < price)
        {
            throw GameErrorException.Invalid($"P-points {p.ProducePoint} are below {price}");
        }
        var before = p.ProducePoint;
        p.ProducePoint -= price;
        if (existing is null)
        {
            card.Customizes.Add(new ProduceCardCustomize { Id = customizeId, CustomizeCount = 1 });
        }
        else
        {
            existing.CustomizeCount = count;
        }
        card.Customizing = true;
        run.Transaction.Put(card);
        SkillEngine.Fire(run, new TriggerContext(ProducePhaseType.CustomizeProduceCard, Card: cardMaster), run.Logger);
        return (before, p.ProducePoint);
    }
}
