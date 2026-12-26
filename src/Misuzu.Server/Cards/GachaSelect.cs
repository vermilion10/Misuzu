using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Google.Protobuf.Collections;
using Misuzu.Server.State;
using Common = Campus.Common.Proto.Client.Common;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Cards;

public sealed partial class Gacha
{
    private const string SelectTable = "GashaSelectPickup";

    public void SelectPickup(UserTransaction tx, GashaSelectPickupRequest request)
    {
        var banner = SelectBanner(tx, request.GashaId);
        var options = banner.GashaSelectPickup;
        var picks = request.PickupRewards;
        if (picks.Count != options.PickupCount || picks.Select(p => p.ResourceId).Distinct().Count() != picks.Count || !picks.All(p => IsOption(options, p)))
        {
            throw GameErrorException.Invalid($"gasha {banner.Id} cannot pick {string.Join(", ", picks.Select(p => p.ResourceId))}");
        }
        var state = new Common.GashaSelectPickup { DrawCount = options.DrawCount };
        state.PickupRewards.AddRange(picks.Select(p => new Common.Reward { ResourceType = p.ResourceType, ResourceId = p.ResourceId }));
        tx.PutLocal(SelectTable, state, banner.Id);
    }

    public GashaDrawSelectPickupResponse DrawSelectPickup(UserTransaction tx, GashaDrawSelectPickupRequest request)
    {
        var banner = SelectBanner(tx, request.GashaId);
        var button = Button(banner, request.GashaButtonId);
        var options = banner.GashaSelectPickup;
        if (options.PickupRewards.Count != options.PickupCount)
        {
            throw GameErrorException.Invalid($"gasha {banner.Id} has no pickup selected");
        }
        var rates = SelectRates(banner);
        var response = new GashaDrawSelectPickupResponse { GashaButton = Press(tx, banner.Id, button, 1) };
        response.DrawResults.AddRange(DrawCards(tx, banner, button, rates, 1));
        response.GashaPoint = AddPoints(tx, banner, response.DrawResults.Count);

        var state = new Common.GashaSelectPickup { DrawCount = options.DrawCount + 1 };
        state.PickupRewards.AddRange(options.PickupRewards);
        tx.PutLocal(SelectTable, state, banner.Id);
        return response;
    }

    public DefaultGashaProbability SelectRates(UserTransaction tx, string gashaId)
    {
        return SelectRates(SelectBanner(tx, gashaId));
    }

    private DefaultGashaProbability SelectRates(Common.Gasha banner)
    {
        var rates = RecordedSelectRates(banner.Id)?.Clone() ?? throw NoRates(banner.Id);
        var parts = new[] { rates.Probability, rates.FixProbability }.OfType<GashaProbability>().ToList();
        if (banner.GashaSelectPickup.PickupRewards is [{ ResourceType: ResourceType.IdolCardSkin } pick])
        {
            foreach (var rarity in parts.SelectMany(p => p.IdolCardRarityProbabilities))
            {
                MovePickup(rarity.Probabilities, pick.ResourceId);
            }
        }
        else if (banner.GashaSelectPickup.PickupRewards.Count == 0)
        {
            foreach (var part in parts)
            {
                RemovePickup(part);
            }
        }
        return rates;
    }

    private void RemovePickup(GashaProbability part)
    {
        foreach (var rarity in part.IdolCardRarityProbabilities.Where(r => r.Probabilities.Any(c => c.IsPickup)).ToList())
        {
            if (rarity.Probabilities.Count == 1)
            {
                part.IdolCardRarityProbabilities.Remove(rarity);
                continue;
            }
            var cards = rarity.Probabilities.OrderBy(c => CardOrder(c.IdolCardSkinId)).ToList();
            foreach (var card in cards)
            {
                card.IsPickup = false;
                card.TenPermyriadProbability = Share(rarity.TenPermyriadProbability, cards.Count);
            }
            rarity.Probabilities.Clear();
            rarity.Probabilities.AddRange(cards);
        }
    }

    private void MovePickup(RepeatedField<IdolCardProbability> cards, string skinId)
    {
        if (cards.FirstOrDefault(c => c.IsPickup) is not { } old || old.IdolCardSkinId == skinId)
        {
            return;
        }
        if (cards.FirstOrDefault(c => c.IdolCardSkinId == skinId) is { } chosen)
        {
            chosen.IdolCardSkinId = old.IdolCardSkinId;
            old.IdolCardSkinId = skinId;
            var others = cards.Where(c => !c.IsPickup).OrderBy(c => CardOrder(c.IdolCardSkinId)).ToList();
            cards.Clear();
            cards.Add(old);
            cards.AddRange(others);
        }
        else
        {
            old.IdolCardSkinId = skinId;
        }
    }

    private long CardOrder(string skinId) => master.Get<Master.IdolCard>(master.Get<Master.IdolCardSkin>(skinId).IdolCardId).Order;

    private DefaultGashaProbability? RecordedSelectRates(string gashaId)
    {
        return Recorded<GashaGetSelectPickupProbabilityResponse>("GetSelectPickupProbability", new GashaGetSelectPickupProbabilityRequest { GashaId = gashaId })?.Probability;
    }

    private Common.Gasha SelectBanner(UserTransaction tx, string gashaId)
    {
        var banner = Banner(gashaId, tx.Now);
        if (banner is not { Type: GashaType.SelectPickup, GashaSelectPickup: not null })
        {
            throw GameErrorException.NotFound($"select pickup gasha {gashaId}");
        }
        Select(tx, banner);
        return banner;
    }

    private static void Select(UserTransaction tx, Common.Gasha banner)
    {
        if (banner.GashaSelectPickup is not { } options)
        {
            return;
        }
        var state = tx.FindLocal<Common.GashaSelectPickup>(SelectTable, banner.Id);
        options.DrawCount = state?.DrawCount ?? 0;
        options.PickupRewards.Clear();
        options.PickupRewards.AddRange(state?.PickupRewards ?? []);
    }

    private static bool IsOption(Common.GashaSelectPickup options, Common.Reward pick) => pick.ResourceType switch
    {
        ResourceType.IdolCardSkin => options.IdolCardSkinIds.Contains(pick.ResourceId),
        ResourceType.SupportCard => options.SupportCardIds.Contains(pick.ResourceId),
        ResourceType.ProduceCardSkin => options.ProduceCardSkinIds.Contains(pick.ResourceId),
        _ => false,
    };
}
