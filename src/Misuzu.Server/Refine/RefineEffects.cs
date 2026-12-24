using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Refine;

public static class RefineEffects
{
    private const string LessonEndTrigger = "p_trigger-end_lesson-lesson";

    public static void ApplyPark(RefineRun run, string parkId)
    {
        var park = run.Master.Find<Master.RefinePark>(parkId) ?? throw GameErrorException.NotFound(parkId);
        Apply(run, park.ProduceEffectIds.Select(id => (id, new ProduceTriggerOrigin { OriginType = ProduceTriggerOriginType.RefinePark, OriginOwnerId = parkId })));
    }

    public static void FireLessonItems(RefineRun run)
    {
        foreach (var owned in run.Progress.ProduceItems.ToList())
        {
            if (run.Master.Find<Master.ProduceItem>(owned.ProduceItemId) is not { } item || !item.IsRefine || item.ProduceTriggerId != LessonEndTrigger || item.FireLimit > 0 && owned.FireCount >= item.FireLimit)
            {
                continue;
            }
            owned.FireCount++;
            var effects = item.Skills.Select(s => run.Master.Find<Master.ProduceItemEffect>(s.ProduceItemEffectId)).OfType<Master.ProduceItemEffect>().Where(e => e.ProduceEffectId.Length > 0);
            Apply(run, effects.Select(e => (e.ProduceEffectId, new ProduceTriggerOrigin { OriginType = ProduceTriggerOriginType.Item, OriginOwnerId = item.Id, OriginId = e.Id })));
        }
    }

    public static void Activate(RefineRun run, IReadOnlyList<int> pickIndexes)
    {
        var rows = Queued(run);
        if (rows.Count == 0)
        {
            throw GameErrorException.Invalid("no refine effect is waiting");
        }
        var first = rows[0];
        if (first.PickRangeType == ProducePickRangeType.Select && (pickIndexes.Count < first.PickCountMin || pickIndexes.Count > first.PickCountMax || pickIndexes.Distinct().Count() != pickIndexes.Count || pickIndexes.Any(i => !first.PickIndexes.Contains(i))))
        {
            throw GameErrorException.Invalid($"refine pick [{string.Join(",", pickIndexes)}] for {first.ProduceEffectId}");
        }
        Resolve(run, first, pickIndexes);
        Continue(run);
    }

    public static void Skip(RefineRun run)
    {
        for (var rows = Queued(run); rows.Count > 0; rows = Queued(run))
        {
            Resolve(run, rows[0], rows[0].PickIndexes.Take(rows[0].PickCountMin).ToList());
        }
    }

    public static void RerollReward(RefineRun run, int rewardIndex)
    {
        var row = Queued(run).FirstOrDefault();
        if (row is null || rewardIndex < 0 || rewardIndex >= row.Rewards.Count)
        {
            throw GameErrorException.Invalid($"no refine effect reward at {rewardIndex}");
        }
        var kind = row.Rewards[rewardIndex].ResourceType switch
        {
            ProduceResourceType.ProduceDrink => RefineRewardKind.DrinkR,
            ProduceResourceType.ProduceItem => RefineRewardKind.ItemR,
            _ => RefineRewardKind.CardR,
        };
        run.SpendReroll();
        row.Rewards[rewardIndex] = RefineRewards.Draw(run, kind, row.Rewards.Select(r => r.ResourceId).ToHashSet(StringComparer.Ordinal));
        run.Transaction.Put(row);
    }

    private static bool HasPending(RefineRun run) => Queued(run).Count > 0;

    private static void Apply(RefineRun run, IEnumerable<(string EffectId, ProduceTriggerOrigin Origin)> effects)
    {
        var start = run.EffectResults.Select(r => r.EffectNumbers[1]).Concat(Queued(run).Select(r => r.Number)).DefaultIfEmpty(0).Max() + 1;
        var number = start;
        foreach (var (effectId, origin) in effects)
        {
            if (run.Master.Find<Master.ProduceEffect>(effectId) is not { } effect)
            {
                continue;
            }
            var row = new UserRefineProgressEffect
            {
                Number = number,
                ProduceEffectType = effect.ProduceEffectType,
                ProduceEffectId = effect.Id,
                OriginType = origin.OriginType,
                OriginId = origin.OriginId,
                OriginOwnerId = origin.OriginOwnerId,
            };
            row.Numbers.Add(start);
            row.Numbers.Add(number);
            number++;
            if (effect.PickRangeType == ProducePickRangeType.Select || HasPending(run))
            {
                run.Transaction.Put(row);
                continue;
            }
            Resolve(run, row, [], false);
        }
        Continue(run);
    }

    private static void Continue(RefineRun run)
    {
        foreach (var row in Queued(run))
        {
            var effect = run.Master.Get<Master.ProduceEffect>(row.ProduceEffectId);
            if (effect.PickRangeType != ProducePickRangeType.Select)
            {
                Resolve(run, row, []);
                continue;
            }
            var candidates = Candidates(run, effect);
            if (candidates.Count == 0)
            {
                run.Transaction.Delete(row);
                continue;
            }
            row.PickRangeType = ProducePickRangeType.Select;
            row.PickCountMin = Math.Min(effect.PickCountMin, candidates.Count);
            row.PickCountMax = Math.Min(Math.Max(1, effect.PickCountMax), candidates.Count);
            row.PickIndexes.Clear();
            row.PickIndexes.AddRange(candidates);
            row.IsNext = true;
            run.Transaction.Put(row);
            return;
        }
    }

    private static List<UserRefineProgressEffect> Queued(RefineRun run) => run.Transaction.All<UserRefineProgressEffect>().OrderBy(e => e.Number).ToList();

    private static List<int> Candidates(RefineRun run, Master.ProduceEffect effect)
    {
        var deck = run.Deck();
        var search = run.Master.Find<Master.ProduceCardSearch>(effect.ProduceCardSearchId);
        var matches = Enumerable.Range(0, deck.Count).Where(i => Matches(run, search, deck[i])).Where(i => effect.ProduceEffectType switch
        {
            ProduceEffectType.ProduceCardUpgrade => run.CanUpgrade(deck[i]),
            ProduceEffectType.ProduceCardDuplicate => run.Master.Find<Master.ProduceCard>(deck[i].ProduceCardId, deck[i].UpgradeCount)?.NoDeckDuplication != true,
            ProduceEffectType.ProduceCardFreeCustomize => CustomizeIds(effect).Any(id => deck[i].FreeCustomizes.All(c => c.Id != id)),
            _ => true,
        }).ToList();
        if (effect.ProduceEffectType == ProduceEffectType.ProduceCardDelete && deck.Count <= 1)
        {
            return [];
        }
        if (search?.OrderType == ProduceCardOrderType.Random)
        {
            matches = matches.OrderBy(_ => run.Random.Next()).ToList();
        }
        return search is { LimitCount: > 0 } ? matches.Take(search.LimitCount).ToList() : matches;
    }

    private static bool Matches(RefineRun run, Master.ProduceCardSearch? search, UserRefineProgressProduceCard card)
    {
        return search is null
            || (search.ProduceCardIds.Count == 0 || search.ProduceCardIds.Contains(card.ProduceCardId))
            && (search.CardSearchTag.Length == 0 || run.Master.Find<Master.ProduceCard>(card.ProduceCardId, card.UpgradeCount)?.SearchTag == search.CardSearchTag);
    }

    private static IEnumerable<string> CustomizeIds(Master.ProduceEffect effect)
    {
        return effect.ProduceRewards.Where(r => r.ResourceType == ProduceResourceType.CardCustomize).Select(r => r.ResourceId);
    }

    private static void Resolve(RefineRun run, UserRefineProgressEffect row, IReadOnlyList<int> picks, bool stored = true)
    {
        if (stored)
        {
            run.Transaction.Delete(row);
        }
        var p = run.Progress;
        var effect = run.Master.Get<Master.ProduceEffect>(row.ProduceEffectId);
        var result = new ProduceEffectResult
        {
            EffectType = effect.ProduceEffectType,
            ProduceEffectId = effect.Id,
            Origin = new ProduceTriggerOrigin { OriginType = row.OriginType, OriginId = row.OriginId, OriginOwnerId = row.OriginOwnerId },
        };
        result.EffectNumbers.AddRange(row.Numbers);
        run.EffectResults.Add(result);
        var value = effect.EffectValueMax <= effect.EffectValueMin ? effect.EffectValueMin : run.Random.Next(effect.EffectValueMin, effect.EffectValueMax + 1);
        switch (effect.ProduceEffectType)
        {
            case ProduceEffectType.StaminaRecoverMultiple:
                Recover(run, result, p.MaxStamina * value / 1000);
                break;
            case ProduceEffectType.StaminaRecoverFix:
                Recover(run, result, value);
                break;
            case ProduceEffectType.MaxStaminaAddition:
                result.EffectValue = value;
                result.BeforeMaxStamina = p.MaxStamina;
                result.BeforeStamina = p.Stamina;
                p.MaxStamina += value;
                p.Stamina += value;
                result.AfterMaxStamina = p.MaxStamina;
                result.AfterStamina = p.Stamina;
                break;
            case ProduceEffectType.ProducePointAddition:
                result.EffectValue = value;
                result.BeforeProducePoint = p.ProducePoint;
                p.ProducePoint += value;
                result.AfterProducePoint = p.ProducePoint;
                break;
            case ProduceEffectType.VocalPermilAddition:
                result.EffectValue = value;
                result.BeforeVocal = p.VocalPermil;
                p.VocalPermil += value;
                result.AfterVocal = p.VocalPermil;
                break;
            case ProduceEffectType.DancePermilAddition:
                result.EffectValue = value;
                result.BeforeDance = p.DancePermil;
                p.DancePermil += value;
                result.AfterDance = p.DancePermil;
                break;
            case ProduceEffectType.VisualPermilAddition:
                result.EffectValue = value;
                result.BeforeVisual = p.VisualPermil;
                p.VisualPermil += value;
                result.AfterVisual = p.VisualPermil;
                break;
            case ProduceEffectType.ProduceReward:
            case ProduceEffectType.ProduceRewardSet:
                result.BeforeMaxStamina = result.AfterMaxStamina = p.MaxStamina;
                result.BeforeStamina = result.AfterStamina = p.Stamina;
                result.BeforeProducePoint = result.AfterProducePoint = p.ProducePoint;
                foreach (var reward in Rewards(run, effect))
                {
                    if (run.Grant(reward) is { } granted)
                    {
                        result.ProvidedRewards.Add(granted);
                    }
                }
                break;
            default:
                ChangeCards(run, effect, result, effect.PickRangeType == ProducePickRangeType.All ? Candidates(run, effect) : picks);
                break;
        }
    }

    private static List<ProduceRewardResult> Rewards(RefineRun run, Master.ProduceEffect effect)
    {
        if (effect.ProduceEffectType == ProduceEffectType.ProduceReward)
        {
            return effect.ProduceRewards.Select(r => new ProduceRewardResult { ResourceType = r.ResourceType, ResourceId = r.ResourceId, ResourceLevel = r.ResourceLevel, Quantity = 1 }).ToList();
        }
        var pool = RefineRewards.Drinks(run, effect.Id.Contains("387-refine", StringComparison.Ordinal) ? ProduceDrinkRarity.Ssr : ProduceDrinkRarity.R);
        return pool.Count == 0 ? [] : [RefineRewards.Reward(run, ProduceResourceType.ProduceDrink, run.Pick(pool))];
    }

    private static void Recover(RefineRun run, ProduceEffectResult result, int value)
    {
        var p = run.Progress;
        result.EffectValue = value;
        result.BeforeStamina = p.Stamina;
        p.Stamina = Math.Min(p.MaxStamina, p.Stamina + value);
        result.AfterStamina = p.Stamina;
    }

    private static void ChangeCards(RefineRun run, Master.ProduceEffect effect, ProduceEffectResult result, IReadOnlyList<int> indexes)
    {
        foreach (var card in indexes.Select(run.DeckCard).ToList())
        {
            result.BeforeProduceCards.Add(RefineRun.Card(card));
            switch (effect.ProduceEffectType)
            {
                case ProduceEffectType.ProduceCardUpgrade:
                    card.UpgradeCount++;
                    run.Transaction.Put(card);
                    result.AfterProduceCards.Add(RefineRun.Card(card));
                    break;
                case ProduceEffectType.ProduceCardDelete:
                    run.DeleteCard(card);
                    break;
                case ProduceEffectType.ProduceCardDuplicate:
                    result.AfterProduceCards.Add(RefineRun.Card(run.AddCard(RefineRun.Card(card))));
                    break;
                case ProduceEffectType.ProduceCardFreeCustomize:
                    card.FreeCustomizes.AddRange(CustomizeIds(effect).Where(id => card.FreeCustomizes.All(c => c.Id != id)).Select(id => new ProduceCardCustomize { Id = id, CustomizeCount = 1 }));
                    run.Transaction.Put(card);
                    result.AfterProduceCards.Add(RefineRun.Card(card));
                    break;
            }
        }
    }
}
