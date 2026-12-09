using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public static class Choices
{
    public static bool IsChoice(Master.ProduceEffect effect)
    {
        return effect.PickRangeType == ProducePickRangeType.Select
            && effect.ProduceEffectType is ProduceEffectType.ProduceRewardSet or ProduceEffectType.ProduceCardUpgrade or ProduceEffectType.ProduceCardDelete;
    }

    public static bool HasPendingChoice(ProduceRun run)
    {
        return run.Transaction.All<UserProduceProgressEffect>().Any(e => e.PickRangeType == ProducePickRangeType.Select);
    }

    public static bool TryHandle(ProduceRun run, Master.ProduceEffect effect, ProduceTriggerOrigin origin, ProduceEffectResult result)
    {
        switch (effect.ProduceEffectType)
        {
            case ProduceEffectType.ProduceReward:
                foreach (var reward in effect.ProduceRewards)
                {
                    Provide(run, result, new UserProduceProgressEffect.Types.Reward { ResourceType = reward.ResourceType, ResourceId = reward.ResourceId, ResourceLevel = reward.ResourceLevel, Quantity = Math.Max(1, result.EffectValue) });
                }
                if (effect.ProduceRewards.Count == 0 && ParseRewardId(effect.Id) is { } parsed)
                {
                    Provide(run, result, parsed);
                }
                result.EffectValue = 0;
                return true;
            case ProduceEffectType.ProduceRewardSet:
            {
                var offered = RewardPools.Offer(run, effect);
                result.EffectValue = 0;
                if (IsChoice(effect) && offered.Count > 0)
                {
                    Queue(run, effect, origin, result, offered, Enumerable.Range(0, offered.Count));
                    return true;
                }
                foreach (var reward in offered)
                {
                    Provide(run, result, reward);
                }
                return true;
            }
            case ProduceEffectType.ProduceCardUpgrade:
            {
                var candidates = DeckIndexes(run, c => CanUpgrade(run, c)).ToList();
                result.EffectValue = 0;
                if (IsChoice(effect))
                {
                    if (candidates.Count > 0)
                    {
                        Queue(run, effect, origin, result, [], candidates);
                    }
                    return true;
                }
                foreach (var index in candidates.OrderBy(_ => run.Random.Next()).Take(Math.Max(1, effect.PickCountMax)))
                {
                    Upgrade(run, index, result);
                }
                return true;
            }
            case ProduceEffectType.ProduceCardDelete:
            {
                var candidates = DeckIndexes(run, _ => true).ToList();
                result.EffectValue = 0;
                if (IsChoice(effect) && candidates.Count > 0)
                {
                    Queue(run, effect, origin, result, [], candidates);
                }
                return true;
            }
            default:
                return false;
        }
    }

    public static IReadOnlyList<ProduceEffectResult> Activate(ProduceRun run, IReadOnlyList<int> pickIndexes, ILogger? logger)
    {
        var rows = run.Transaction.All<UserProduceProgressEffect>().OrderBy(e => e.Number).ToList();
        var pending = rows.FirstOrDefault(e => e.PickRangeType == ProducePickRangeType.Select)
            ?? throw GameErrorException.Invalid("no effect is waiting for a choice");
        var picks = pickIndexes.Where(i => pending.PickIndexes.Contains(i)).Distinct().ToList();
        if (picks.Count < pending.PickCountMin || (pending.PickCountMax > 0 && picks.Count > pending.PickCountMax))
        {
            throw GameErrorException.Invalid($"pick {string.Join(",", pickIndexes)} for {pending.ProduceEffectId}");
        }
        var results = new List<ProduceEffectResult>();
        foreach (var row in rows.Where(r => r.Number < pending.Number))
        {
            results.Add(ApplyQueued(run, row, logger));
        }
        var result = Snapshot(run, pending);
        switch (pending.Type)
        {
            case ProduceEffectType.ProduceRewardSet:
                foreach (var index in picks.Where(i => i < pending.Rewards.Count))
                {
                    Provide(run, result, pending.Rewards[index]);
                }
                break;
            case ProduceEffectType.ProduceCardUpgrade:
                foreach (var index in picks)
                {
                    Upgrade(run, index, result);
                }
                break;
            case ProduceEffectType.ProduceCardDelete:
                var deck = run.ActiveDeck();
                foreach (var index in picks.Where(i => i >= 0 && i < deck.Count))
                {
                    deck[index].Deleted = true;
                    run.Transaction.Put(deck[index]);
                }
                break;
        }
        run.Transaction.Delete(pending);
        After(run, result);
        results.Add(result);
        foreach (var row in rows.Where(r => r.Number > pending.Number))
        {
            if (row.PickRangeType == ProducePickRangeType.Select)
            {
                row.IsNext = true;
                run.Transaction.Put(row);
                break;
            }
            results.Add(ApplyQueued(run, row, logger));
        }
        return results;
    }

    public static void Reroll(ProduceRun run)
    {
        var p = run.Progress;
        var pending = run.Transaction.All<UserProduceProgressEffect>().Where(e => e.PickRangeType == ProducePickRangeType.Select).OrderBy(e => e.Number).FirstOrDefault()
            ?? throw GameErrorException.Invalid("no choice to reroll");
        if (pending.Type != ProduceEffectType.ProduceRewardSet || p.ProduceCardRemainSelectRerollCount <= 0)
        {
            throw GameErrorException.Invalid("this choice cannot be rerolled");
        }
        var effect = run.Master.Get<Master.ProduceEffect>(pending.ProduceEffectId);
        var offered = RewardPools.Offer(run, effect);
        pending.Rewards.Clear();
        pending.Rewards.AddRange(offered);
        pending.PickIndexes.Clear();
        pending.PickIndexes.AddRange(Enumerable.Range(0, offered.Count));
        foreach (var row in run.Transaction.All<UserProduceProgressEffect>())
        {
            run.Transaction.Put(row.Number == pending.Number ? pending : row);
        }
        p.ProduceCardRemainSelectRerollCount--;
    }

    public static void Queue(ProduceRun run, Master.ProduceEffect effect, ProduceTriggerOrigin origin, ProduceEffectResult result, IEnumerable<UserProduceProgressEffect.Types.Reward> rewards, IEnumerable<int> pickIndexes)
    {
        var row = Row(effect, origin, result);
        row.PickRangeType = ProducePickRangeType.Select;
        row.PickCountMin = Math.Max(1, effect.PickCountMin);
        row.PickCountMax = Math.Max(1, effect.PickCountMax);
        row.IsNext = !HasPendingChoice(run);
        row.Rewards.AddRange(rewards);
        row.PickIndexes.AddRange(pickIndexes);
        run.Transaction.Put(row);
        run.DiscardEffectResult(result);
    }

    public static void QueueAuto(ProduceRun run, Master.ProduceEffect effect, ProduceTriggerOrigin origin, ProduceEffectResult result, string? triggerId)
    {
        var row = Row(effect, origin, result);
        if (triggerId is not null)
        {
            row.OriginProduceTriggerIds.Add(triggerId);
        }
        run.Transaction.Put(row);
        run.DiscardEffectResult(result);
    }

    public static ProduceRewardResult? Grant(ProduceRun run, UserProduceProgressEffect.Types.Reward reward, ProduceResourceOriginType origin = ProduceResourceOriginType.Unknown)
    {
        var p = run.Progress;
        var quantity = Math.Max(1, reward.Quantity);
        switch (reward.ResourceType)
        {
            case ProduceResourceType.ProduceCard:
                run.AddCard(reward.ResourceId, reward.ResourceLevel, origin);
                break;
            case ProduceResourceType.ProduceDrink:
                if (p.ProduceDrinkGetDisableTurn > 0) return null;
                p.ProduceDrinkIds.Add(reward.ResourceId);
                break;
            case ProduceResourceType.ProduceItem:
                if (p.ProduceItemGetDisableTurn > 0) return null;
                p.ProduceItems.Add(new UserProduceProgress.Types.ProduceItem { ProduceItemId = reward.ResourceId });
                break;
            case ProduceResourceType.ProducePoint:
                p.ProducePoint += quantity;
                break;
            case ProduceResourceType.Stamina:
                run.ChangeStamina(quantity);
                break;
            default:
                return null;
        }
        var result = new ProduceRewardResult { ResourceType = reward.ResourceType, ResourceId = reward.ResourceId, Quantity = quantity };
        if (reward.ResourceLevel > 0)
        {
            result.ResourceLevel = reward.ResourceLevel;
        }
        return result;
    }

    private static UserProduceProgressEffect Row(Master.ProduceEffect effect, ProduceTriggerOrigin origin, ProduceEffectResult result)
    {
        var row = new UserProduceProgressEffect
        {
            Number = result.EffectNumbers[1],
            Type = effect.ProduceEffectType,
            ProduceEffectId = effect.Id,
            OriginType = origin.OriginType,
            OriginId = origin.OriginId,
            OriginOwnerId = origin.OriginOwnerId,
            OriginLevel = origin.OriginLevel,
        };
        row.Numbers.AddRange(result.EffectNumbers);
        return row;
    }

    private static ProduceEffectResult ApplyQueued(ProduceRun run, UserProduceProgressEffect row, ILogger? logger)
    {
        run.Transaction.Delete(row);
        var origin = new ProduceTriggerOrigin { OriginType = row.OriginType, OriginId = row.OriginId, OriginOwnerId = row.OriginOwnerId, OriginLevel = row.OriginLevel };
        var effect = run.Master.Find<Master.ProduceEffect>(row.ProduceEffectId);
        if (effect is null)
        {
            logger?.LogWarning("Queued produce effect {Effect} is not in the master data", row.ProduceEffectId);
            return new ProduceEffectResult { EffectType = row.Type, ProduceEffectId = row.ProduceEffectId, Origin = origin };
        }
        var owner = row.OriginType == ProduceTriggerOriginType.SupportCard ? run.SupportCards.FirstOrDefault(c => c.SupportCardId == row.OriginOwnerId) : null;
        var count = run.EffectResults.Count;
        run.ResolvingQueue = true;
        try
        {
            Effects.Apply(run, effect, origin, owner, logger);
        }
        finally
        {
            run.ResolvingQueue = false;
        }
        if (row.OriginType is ProduceTriggerOriginType.SupportCard or ProduceTriggerOriginType.Memory or ProduceTriggerOriginType.Character or ProduceTriggerOriginType.IdolCard)
        {
            SkillEngine.CountQueued(run, row.OriginType, row.OriginOwnerId, row.OriginId);
        }
        if (run.EffectResults.Count == count)
        {
            return new ProduceEffectResult { EffectType = row.Type, ProduceEffectId = row.ProduceEffectId, Origin = origin };
        }
        var result = run.EffectResults[count];
        run.EffectResults.RemoveAt(count);
        result.EffectNumbers.Clear();
        result.EffectNumbers.AddRange(row.Numbers);
        return result;
    }

    private static ProduceEffectResult Snapshot(ProduceRun run, UserProduceProgressEffect pending)
    {
        var p = run.Progress;
        var result = new ProduceEffectResult
        {
            EffectType = pending.Type,
            ProduceEffectId = pending.ProduceEffectId,
            Origin = new ProduceTriggerOrigin { OriginType = pending.OriginType, OriginId = pending.OriginId, OriginOwnerId = pending.OriginOwnerId, OriginLevel = pending.OriginLevel },
            BeforeMaxStamina = p.MaxStamina,
            BeforeStamina = p.Stamina,
            BeforeProducePoint = p.ProducePoint,
            BeforeVocal = p.Vocal,
            BeforeDance = p.Dance,
            BeforeVisual = p.Visual,
            BeforeVoteCount = p.VoteCount,
        };
        result.EffectNumbers.AddRange(pending.Numbers);
        return result;
    }

    private static void After(ProduceRun run, ProduceEffectResult result)
    {
        var p = run.Progress;
        result.AfterMaxStamina = p.MaxStamina;
        result.AfterStamina = p.Stamina;
        result.AfterProducePoint = p.ProducePoint;
        result.AfterVocal = p.Vocal;
        result.AfterDance = p.Dance;
        result.AfterVisual = p.Visual;
        result.AfterVoteCount = p.VoteCount;
    }

    private static void Provide(ProduceRun run, ProduceEffectResult result, UserProduceProgressEffect.Types.Reward reward)
    {
        if (Grant(run, reward) is { } granted)
        {
            result.ProvidedRewards.Add(granted);
        }
    }

    private static IEnumerable<int> DeckIndexes(ProduceRun run, Func<UserProduceProgressProduceCard, bool> filter)
    {
        var deck = run.ActiveDeck();
        for (var i = 0; i < deck.Count; i++)
        {
            if (filter(deck[i])) yield return i;
        }
    }

    private static bool CanUpgrade(ProduceRun run, UserProduceProgressProduceCard card)
    {
        return run.Master.Find<Master.ProduceCard>(card.ProduceCardId, card.UpgradeCount + 1) is not null;
    }

    private static void Upgrade(ProduceRun run, int index, ProduceEffectResult result)
    {
        var deck = run.ActiveDeck();
        if (index < 0 || index >= deck.Count || !CanUpgrade(run, deck[index]))
        {
            return;
        }
        var card = deck[index];
        card.UpgradeCount++;
        run.Transaction.Put(card);
        result.EffectTargetId = card.ProduceCardId;
    }

    private static UserProduceProgressEffect.Types.Reward? ParseRewardId(string effectId)
    {
        foreach (var (marker, type) in new[] { ("-produce_item-", ProduceResourceType.ProduceItem), ("-produce_drink-", ProduceResourceType.ProduceDrink), ("-produce_card-", ProduceResourceType.ProduceCard) })
        {
            var at = effectId.IndexOf(marker, StringComparison.Ordinal);
            if (at >= 0)
            {
                return new UserProduceProgressEffect.Types.Reward { ResourceType = type, ResourceId = effectId[(at + marker.Length)..], Quantity = 1 };
            }
        }
        return null;
    }
}
