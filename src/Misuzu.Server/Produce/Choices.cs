using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public static class Choices
{
    private const int OfferCount = 3;

    public static bool IsChoice(Master.ProduceEffect effect)
    {
        return IsCardChange(effect.ProduceEffectType)
            || (effect.PickRangeType == ProducePickRangeType.Select
                && effect.ProduceEffectType is ProduceEffectType.ProduceRewardSet or ProduceEffectType.ProduceCardUpgrade or ProduceEffectType.ProduceCardDelete)
            || (effect.PickRangeType == ProducePickRangeType.Select && effect.ProduceEffectType == ProduceEffectType.ProduceReward && effect.ProduceRewards.Count > 1)
            || effect.ProduceEffectType == ProduceEffectType.ProduceCustomizeItemUpgrade;
    }

    public static bool HasPendingChoice(ProduceRun run)
    {
        return run.Transaction.All<UserProduceProgressEffect>().Any(IsPending);
    }

    private static bool IsCardChange(ProduceEffectType type) => type is ProduceEffectType.ProduceCardChange or ProduceEffectType.ProduceCardChangeSelect;

    private static bool IsPending(UserProduceProgressEffect row) => row.PickRangeType == ProducePickRangeType.Select || IsCardChange(row.Type);

    public static bool TryHandle(ProduceRun run, Master.ProduceEffect effect, ProduceTriggerOrigin origin, ProduceEffectResult result)
    {
        switch (effect.ProduceEffectType)
        {
            case ProduceEffectType.ProduceReward when IsChoice(effect):
            {
                var offered = effect.ProduceRewards
                    .Select(r => new UserProduceProgressEffect.Types.Reward { ResourceType = r.ResourceType, ResourceId = r.ResourceId, ResourceLevel = EventLevel(run, origin, r.ResourceType, r.ResourceId, r.ResourceLevel), Quantity = 1 })
                    .ToList();
                if (effect.Id.Contains("card_set-legend", StringComparison.Ordinal))
                {
                    var allowed = LegendCards(run);
                    if (allowed.Count > 0)
                    {
                        offered = offered.Where(r => allowed.Contains(r.ResourceId)).ToList();
                    }
                }
                result.EffectValue = 0;
                if (offered.Count > 0)
                {
                    Queue(run, effect, origin, result, offered, Enumerable.Range(0, offered.Count));
                }
                return true;
            }
            case ProduceEffectType.ProduceReward:
                foreach (var reward in effect.ProduceRewards)
                {
                    Provide(run, result, new UserProduceProgressEffect.Types.Reward { ResourceType = reward.ResourceType, ResourceId = reward.ResourceId, ResourceLevel = EventLevel(run, origin, reward.ResourceType, reward.ResourceId, reward.ResourceLevel), Quantity = Math.Max(1, result.EffectValue) });
                }
                if (effect.ProduceRewards.Count == 0 && ParseRewardId(effect.Id) is { } parsed)
                {
                    parsed.ResourceLevel = EventLevel(run, origin, parsed.ResourceType, parsed.ResourceId, parsed.ResourceLevel);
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
                var candidates = DeckIndexes(run, c => CanUpgrade(run, c) && InSearch(run, effect, c)).ToList();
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
                var candidates = DeckIndexes(run, c => InSearch(run, effect, c)).ToList();
                result.EffectValue = 0;
                if (IsChoice(effect))
                {
                    if (candidates.Count > 0)
                    {
                        Queue(run, effect, origin, result, [], candidates);
                    }
                    return true;
                }
                var deck = run.ActiveDeck();
                foreach (var card in candidates.OrderBy(_ => run.Random.Next()).Take(Math.Max(1, effect.PickCountMax)).Select(i => deck[i]).ToList())
                {
                    Remove(run, card, result);
                }
                return true;
            }
            case ProduceEffectType.ProduceCardChange:
            case ProduceEffectType.ProduceCardChangeSelect:
                QueueCardChange(run, effect, origin, result);
                return true;
            case ProduceEffectType.ProduceCustomizeItemUpgrade:
            {
                var offered = CustomizeItems.Upgrades(run);
                result.EffectValue = 0;
                if (offered.Count > 0)
                {
                    Queue(run, effect, origin, result, offered, Enumerable.Range(0, offered.Count));
                }
                return true;
            }
            default:
                return false;
        }
    }

    private static int EventLevel(ProduceRun run, ProduceTriggerOrigin origin, ProduceResourceType type, string cardId, int level)
    {
        return level == 0 && type == ProduceResourceType.ProduceCard && origin.OriginType == ProduceTriggerOriginType.Event
            && run.SupportCards.Any(s => s.EventProduceCardUpgrade && origin.OriginOwnerId.StartsWith($"event-detail-{s.SupportCardId}-", StringComparison.Ordinal))
            && run.Master.Find<Master.ProduceCard>(cardId, 1) is not null ? 1 : level;
    }

    public static void ChangeUpgrade(ProduceRun run, Master.ProduceEffect effect, ProduceEffectResult result)
    {
        var upgrade = result.EffectValue;
        result.EffectValue = 0;
        var replacement = run.Master.All<Master.ProduceSkill>()
            .FirstOrDefault(s => s.ProduceEffectId1 == effect.Id || s.ProduceEffectId2 == effect.Id || s.ProduceEffectId3 == effect.Id)?
            .ProduceDescriptions.LastOrDefault(d => d.ProduceDescriptionType == ProduceDescriptionType.ProduceCard)?.TargetId;
        var targets = DeckIndexes(run, c => run.Master.Find<Master.ProduceCard>(c.ProduceCardId, c.UpgradeCount) is { } card && CardSearch.Matches(run, effect.ProduceCardSearchId, card)).ToList();
        if (replacement is null || targets.Count == 0 || run.Master.Find<Master.ProduceCard>(replacement, upgrade) is null)
        {
            run.Logger?.LogWarning("Card change {Effect} found {Targets} cards to replace with {Card}", effect.Id, targets.Count, replacement);
            return;
        }
        var target = targets[run.Random.Next(targets.Count)];
        ChangeCard(run, result, target, new UserProduceProgressEffect.Types.Reward { ResourceType = ProduceResourceType.ProduceCard, ResourceId = replacement }, upgrade);
    }

    private static void QueueCardChange(ProduceRun run, Master.ProduceEffect effect, ProduceTriggerOrigin origin, ProduceEffectResult result)
    {
        result.EffectValue = 0;
        var search = effect.ProduceCardSearchId;
        var targets = DeckIndexes(run, c => search.Length == 0 || run.Master.All<Master.ProduceCard>().FirstOrDefault(m => m.Id == c.ProduceCardId && m.UpgradeCount == c.UpgradeCount) is not { } card || CardSearch.Matches(run, search, card)).ToList();
        var offered = RewardPools.Offer(run, effect);
        if (targets.Count == 0 || offered.Count == 0)
        {
            return;
        }
        var row = Row(effect, origin, result);
        row.PickCountMin = 1;
        row.PickCountMax = 1;
        row.IsNext = !HasPendingChoice(run);
        if (effect.ProduceEffectType == ProduceEffectType.ProduceCardChangeSelect)
        {
            row.PickRangeType = ProducePickRangeType.Select;
            row.Rewards.AddRange(offered.Take(OfferCount));
            row.PickIndexes.AddRange(Enumerable.Range(0, row.Rewards.Count));
            row.PickIndexes2.AddRange(targets);
        }
        else
        {
            row.PickRangeType = effect.PickRangeType == ProducePickRangeType.Unknown ? ProducePickRangeType.Random : effect.PickRangeType;
            var reward = offered[0];
            if (row.PickRangeType == ProducePickRangeType.Random)
            {
                var target = targets[run.Random.Next(targets.Count)];
                reward.ResourceLevel = run.ActiveDeck()[target].UpgradeCount;
                row.PickIndexes.Add(target);
            }
            else
            {
                row.PickIndexes.AddRange(targets);
            }
            row.Rewards.Add(reward);
        }
        run.Transaction.Put(row);
        run.DiscardEffectResult(result);
    }

    private static void ChangeCard(ProduceRun run, ProduceEffectResult result, int deckIndex, UserProduceProgressEffect.Types.Reward reward, int? upgradeCount = null)
    {
        var deck = run.ActiveDeck();
        if (deckIndex < 0 || deckIndex >= deck.Count)
        {
            throw GameErrorException.Invalid($"deck index {deckIndex}");
        }
        var old = deck[deckIndex];
        old.Deleted = true;
        run.Transaction.Put(old);
        var added = run.AddCard(reward.ResourceId, upgradeCount ?? old.UpgradeCount, ProduceResourceOriginType.Unknown, upgradeCount is null);
        result.BeforeProduceCards.Add(new ProduceCard { Id = old.ProduceCardId, UpgradeCount = old.UpgradeCount });
        result.AfterProduceCards.Add(new ProduceCard { Id = added.ProduceCardId, UpgradeCount = added.UpgradeCount });
    }

    public static IReadOnlyList<ProduceEffectResult> Activate(ProduceRun run, IReadOnlyList<int> pickIndexes, IReadOnlyList<int> pickIndexes2, ILogger? logger)
    {
        var rows = run.Transaction.All<UserProduceProgressEffect>().OrderBy(e => e.Number).ToList();
        var pending = rows.FirstOrDefault(IsPending);
        if (pending is null)
        {
            if (rows.Count == 0)
            {
                throw GameErrorException.Invalid("no effect is waiting for a choice");
            }
            return rows.Select(row => ApplyQueued(run, row, logger)).ToList();
        }
        var picks = pickIndexes.Where(i => pending.PickIndexes.Contains(i)).Distinct().ToList();
        var declined = picks.Count == 0 && pending.Type is ProduceEffectType.ProduceCardChange or ProduceEffectType.ProduceRewardSet or ProduceEffectType.ProduceReward;
        if (!declined && (picks.Count < pending.PickCountMin || (pending.PickCountMax > 0 && picks.Count > pending.PickCountMax)))
        {
            throw GameErrorException.Invalid($"pick {string.Join(",", pickIndexes)} for {pending.ProduceEffectId}");
        }
        var results = new List<ProduceEffectResult>();
        foreach (var row in rows.Where(r => r.Number < pending.Number))
        {
            results.Add(ApplyQueued(run, row, logger));
        }
        var result = Snapshot(run, pending);
        run.Transaction.Delete(pending);
        switch (pending.Type)
        {
            case ProduceEffectType.ProduceRewardSet:
            case ProduceEffectType.ProduceReward:
            case ProduceEffectType.ProduceCustomizeItemUpgrade:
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
                    Remove(run, deck[index], result);
                }
                break;
            case ProduceEffectType.ProduceCardChange when !declined:
                ChangeCard(run, result, picks[0], pending.Rewards[0]);
                break;
            case ProduceEffectType.ProduceCardChangeSelect:
                var target = pickIndexes2.FirstOrDefault(i => pending.PickIndexes2.Contains(i), -1);
                if (target < 0 || picks[0] >= pending.Rewards.Count)
                {
                    throw GameErrorException.Invalid($"card change pick {string.Join(",", pickIndexes)} / {string.Join(",", pickIndexes2)}");
                }
                ChangeCard(run, result, target, pending.Rewards[picks[0]]);
                break;
        }
        After(run, result);
        results.Add(result);
        var queued = run.Transaction.All<UserProduceProgressEffect>().OrderBy(e => e.Number).ToList();
        foreach (var row in queued)
        {
            if (IsPending(row))
            {
                row.IsNext = true;
                run.Transaction.Put(row);
                break;
            }
            results.Add(ApplyQueued(run, row, logger));
        }
        return results;
    }

    public static void Exclude(ProduceRun run, int pickIndex)
    {
        var p = run.Progress;
        if (p.ProduceCardRemainExcludeCount <= 0)
        {
            throw GameErrorException.Invalid("no card exclusions left");
        }
        var pending = run.Transaction.All<UserProduceProgressEffect>().Where(e => e.PickRangeType == ProducePickRangeType.Select && e.Type is ProduceEffectType.ProduceRewardSet or ProduceEffectType.ProduceCardChangeSelect)
            .OrderBy(e => e.Number).FirstOrDefault();
        if (pending is not null)
        {
            if (pickIndex < 0 || pickIndex >= pending.Rewards.Count || pending.Rewards[pickIndex].ResourceType != ProduceResourceType.ProduceCard)
            {
                throw GameErrorException.Invalid($"exclude index {pickIndex}");
            }
            var effect = run.Master.Get<Master.ProduceEffect>(pending.ProduceEffectId);
            var replacement = Replacement(run, pending.Rewards.Select(r => r.ResourceId), pending.Rewards[pickIndex].ResourceId, () => RewardPools.Offer(run, effect));
            var excluded = pending.Rewards[pickIndex].ResourceId;
            p.ExcludeProduceCardIds.Add(excluded);
            if (replacement is null && pending.Rewards.Count == 1)
            {
                if (!Refill(run, pending, excluded))
                {
                    throw new GameErrorException(ErrorCode.Unknown, "no other card to offer", "continue_toast");
                }
            }
            else if (replacement is null)
            {
                pending.Rewards.RemoveAt(pickIndex);
                pending.PickIndexes.Clear();
                pending.PickIndexes.AddRange(Enumerable.Range(0, pending.Rewards.Count));
            }
            else
            {
                pending.Rewards[pickIndex] = replacement;
            }
            run.Transaction.Put(pending);
        }
        else
        {
            var present = run.Transaction.All<UserProduceProgressPresent>().Where(r => !r.Received && r.DisplayType == ProduceDisplayType.Choice && r.Rewards.Count > 0 && r.Rewards.All(w => w.ResourceType == ProduceResourceType.ProduceCard))
                .OrderBy(r => r.PositionNumber).FirstOrDefault()
                ?? throw GameErrorException.Invalid("no card offer to exclude from");
            if (pickIndex < 0 || pickIndex >= present.Rewards.Count)
            {
                throw GameErrorException.Invalid($"exclude index {pickIndex}");
            }
            var excluded = present.Rewards[pickIndex].ResourceId;
            p.ExcludeProduceCardIds.Add(excluded);
            var replacement = Replacement(run, present.Rewards.Select(r => r.ResourceId), excluded, () => Present.OfferCards(run, OfferCount));
            if (replacement is null && present.Rewards.Count == 1)
            {
                replacement = Unrestricted(run, () => Present.OfferCards(run, OfferCount)).FirstOrDefault(r => r.ResourceId != excluded)
                    ?? throw new GameErrorException(ErrorCode.Unknown, "no other card to offer", "continue_toast");
            }
            if (replacement is null)
            {
                present.Rewards.RemoveAt(pickIndex);
            }
            else
            {
                present.Rewards[pickIndex] = new UserProduceProgressPresent.Types.Reward { ResourceType = replacement.ResourceType, ResourceId = replacement.ResourceId, ResourceLevel = replacement.ResourceLevel, Quantity = Math.Max(1, replacement.Quantity) };
            }
            present.RewardCount = present.Rewards.Count;
            run.Transaction.Put(present);
        }
        p.ProduceCardRemainExcludeCount--;
    }

    public static void Repair(ProduceRun run)
    {
        foreach (var row in run.Transaction.All<UserProduceProgressEffect>().Where(e => e.PickRangeType == ProducePickRangeType.Select && e.Type is ProduceEffectType.ProduceRewardSet or ProduceEffectType.ProduceCardChangeSelect).Where(e => e.Rewards.Count == 0).ToList())
        {
            if (Refill(run, row, ""))
            {
                run.Transaction.Put(row);
            }
        }
    }

    private static bool Refill(ProduceRun run, UserProduceProgressEffect row, string excluded)
    {
        var effect = run.Master.Get<Master.ProduceEffect>(row.ProduceEffectId);
        var offered = RewardPools.Offer(run, effect);
        if (offered.Count == 0)
        {
            offered = Unrestricted(run, () => RewardPools.Offer(run, effect)).Where(r => r.ResourceId != excluded).ToList();
        }
        if (offered.Count == 0)
        {
            return false;
        }
        row.Rewards.Clear();
        row.Rewards.AddRange(offered.Take(OfferCount));
        row.PickIndexes.Clear();
        row.PickIndexes.AddRange(Enumerable.Range(0, row.Rewards.Count));
        return true;
    }

    private static List<UserProduceProgressEffect.Types.Reward> Unrestricted(ProduceRun run, Func<List<UserProduceProgressEffect.Types.Reward>> draw)
    {
        var excluded = run.Progress.ExcludeProduceCardIds.ToList();
        run.Progress.ExcludeProduceCardIds.Clear();
        try
        {
            return draw();
        }
        finally
        {
            run.Progress.ExcludeProduceCardIds.Clear();
            run.Progress.ExcludeProduceCardIds.AddRange(excluded);
        }
    }

    private static HashSet<string> LegendCards(ProduceRun run)
    {
        var idolCard = run.Master.Get<Master.IdolCard>(run.Progress.IdolCardId);
        var produceId = ProduceLayouts.SharedContentId(run.Progress.ProduceId).Replace('_', '-');
        return run.Master.All<Master.ProduceLegendProduceCard>()
            .Where(l => l.ProduceId == produceId && l.ExamEffectType == idolCard.ExamEffectType)
            .SelectMany(l => l.ProduceCardIds)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static void RerollPresent(ProduceRun run)
    {
        var p = run.Progress;
        var present = run.Transaction.All<UserProduceProgressPresent>().Where(r => !r.Received && r.DisplayType == ProduceDisplayType.Choice && r.Rewards.Count > 0 && r.Rewards.All(w => w.ResourceType == ProduceResourceType.ProduceCard))
            .OrderBy(r => r.PositionNumber).FirstOrDefault()
            ?? throw GameErrorException.Invalid("no choice to reroll");
        if (p.ProduceCardRemainSelectRerollCount <= 0)
        {
            throw GameErrorException.Invalid("no rerolls left");
        }
        var offered = Present.OfferCards(run, Math.Max(OfferCount, present.Rewards.Count), present.Rewards.Select(r => r.ResourceId).ToHashSet(StringComparer.Ordinal));
        present.Rewards.Clear();
        present.Rewards.AddRange(offered.Select(c => new UserProduceProgressPresent.Types.Reward { ResourceType = c.ResourceType, ResourceId = c.ResourceId, ResourceLevel = c.ResourceLevel, Quantity = 1 }));
        present.RewardCount = present.Rewards.Count;
        run.Transaction.Put(present);
        p.ProduceCardRemainSelectRerollCount--;
    }

    private static UserProduceProgressEffect.Types.Reward? Replacement(ProduceRun run, IEnumerable<string> offered, string excluded, Func<List<UserProduceProgressEffect.Types.Reward>> draw)
    {
        var taken = offered.Append(excluded).ToHashSet(StringComparer.Ordinal);
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var candidate = draw().FirstOrDefault(r => r.ResourceType == ProduceResourceType.ProduceCard && !taken.Contains(r.ResourceId));
            if (candidate is not null)
            {
                return candidate;
            }
        }
        return null;
    }

    public static void Reroll(ProduceRun run)
    {
        var p = run.Progress;
        var pending = run.Transaction.All<UserProduceProgressEffect>().Where(e => e.PickRangeType == ProducePickRangeType.Select).OrderBy(e => e.Number).FirstOrDefault();
        if (pending is null)
        {
            RerollPresent(run);
            return;
        }
        if (pending.Type is not (ProduceEffectType.ProduceRewardSet or ProduceEffectType.ProduceCardChangeSelect) || p.ProduceCardRemainSelectRerollCount <= 0)
        {
            throw GameErrorException.Invalid("this choice cannot be rerolled");
        }
        var effect = run.Master.Get<Master.ProduceEffect>(pending.ProduceEffectId);
        var offered = RewardPools.Offer(run, effect);
        if (offered.Count == 0)
        {
            offered = Unrestricted(run, () => RewardPools.Offer(run, effect));
        }
        if (offered.Count == 0)
        {
            throw new GameErrorException(ErrorCode.Unknown, "no other card to offer", "continue_toast");
        }
        if (pending.Type == ProduceEffectType.ProduceCardChangeSelect)
        {
            offered = offered.Take(OfferCount).ToList();
        }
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
                if (p.ProduceDrinkGetDisableTurn > 0 || p.ProduceDrinkIds.Count >= run.DrinkLimit) return null;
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
            case ProduceResourceType.ProduceCustomizeItem:
                CustomizeItems.Set(run, reward.ResourceId);
                break;
            case ProduceResourceType.Star:
                quantity = quantity * (1000 + p.StarPermil) / 1000;
                p.Star += quantity;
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
        else if (row.OriginType == ProduceTriggerOriginType.Item)
        {
            SkillEngine.CountQueuedItem(run, row);
        }
        else if (row.OriginType == ProduceTriggerOriginType.ProduceCustomizeItem)
        {
            CustomizeItems.CountQueued(run, row);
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
            BeforeHighScoreGold = p.HighScoreGold,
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
        result.AfterHighScoreGold = p.HighScoreGold;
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

    private static bool InSearch(ProduceRun run, Master.ProduceEffect effect, UserProduceProgressProduceCard card)
    {
        return effect.ProduceCardSearchId.Length == 0 || run.Master.Find<Master.ProduceCard>(card.ProduceCardId, card.UpgradeCount) is not { } master || CardSearch.Matches(run, effect.ProduceCardSearchId, master);
    }

    private static void Remove(ProduceRun run, UserProduceProgressProduceCard card, ProduceEffectResult result)
    {
        result.BeforeProduceCards.Add(new ProduceCard { Id = card.ProduceCardId, UpgradeCount = card.UpgradeCount });
        run.DeleteCard(card);
    }

    private static bool CanUpgrade(ProduceRun run, UserProduceProgressProduceCard card)
    {
        return card.UpgradeCount < 1 && run.Master.Find<Master.ProduceCard>(card.ProduceCardId, card.UpgradeCount + 1) is not null;
    }

    private static void Upgrade(ProduceRun run, int index, ProduceEffectResult result)
    {
        var deck = run.ActiveDeck();
        if (index < 0 || index >= deck.Count || !CanUpgrade(run, deck[index]))
        {
            return;
        }
        var card = deck[index];
        result.EffectTargetId = card.ProduceCardId;
        run.UpgradeCard(card);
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
