using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public static class RewardPools
{
    private const int OfferCount = 3;

    private static readonly (string Token, string[] Ids)[] ItemSets =
    [
        ("produce_004-end_mid1", ["pitem_00-3-095-0", "pitem_01-3-100-0", "pitem_01-3-101-0", "pitem_02-3-102-0", "pitem_02-3-103-0", "pitem_03-3-104-0", "pitem_03-3-105-0"]),
        ("produce_005-end_mid1", ["pitem_00-3-097-0", "pitem_00-3-098-0", "pitem_00-3-099-0"]),
        ("produce_005-end_mid2", ["pitem_00-3-002-0", "pitem_01-3-176-0", "pitem_01-3-177-0", "pitem_02-3-178-0", "pitem_02-3-179-0", "pitem_03-3-180-0", "pitem_03-3-181-0"]),
        ("produce_006-end_mid1", ["pitem_00-3-192-0", "pitem_01-3-186-0", "pitem_01-3-187-0", "pitem_02-3-188-0", "pitem_02-3-189-0", "pitem_03-3-190-0", "pitem_03-3-191-0"]),
        ("end_mid", ["pitem_00-3-002-0", "pitem_01-3-003-0", "pitem_01-3-004-0", "pitem_02-3-005-0", "pitem_02-3-006-0", "pitem_03-3-007-0", "pitem_03-3-008-0"]),
    ];

    private static readonly Dictionary<ProduceExamEffectType, string> FinalItems = new()
    {
        [ProduceExamEffectType.ExamParameterBuff] = "pitem_01-3-266-0",
        [ProduceExamEffectType.ExamLessonBuff] = "pitem_01-3-267-0",
        [ProduceExamEffectType.ExamReview] = "pitem_02-3-268-0",
        [ProduceExamEffectType.ExamCardPlayAggressive] = "pitem_02-3-269-0",
        [ProduceExamEffectType.ExamConcentration] = "pitem_03-3-270-0",
        [ProduceExamEffectType.ExamFullPower] = "pitem_03-3-271-0",
    };

    public static List<UserProduceProgressEffect.Types.Reward> Offer(ProduceRun run, Master.ProduceEffect effect)
    {
        var setId = SetId(effect.Id);
        var tokens = setId.Split('-', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        var random = effect.PickRangeType == ProducePickRangeType.Random || tokens.Contains("random");
        var count = random ? Math.Max(1, effect.PickCountMax) : Math.Max(OfferCount, effect.PickCountMax);
        var type = effect.ProduceResourceType;
        if (type == ProduceResourceType.Unknown)
        {
            type = tokens.Contains("drink_set") || tokens.Contains("drink") ? ProduceResourceType.ProduceDrink
                : tokens.Contains("item_set") ? ProduceResourceType.ProduceItem
                : ProduceResourceType.ProduceCard;
        }
        return type switch
        {
            ProduceResourceType.ProduceDrink => Drinks(run, tokens, count),
            ProduceResourceType.ProduceItem when tokens.Contains(RushRun.ItemSetToken) => Sample(run, RushRun.Items(run), count).Select(id => Reward(ProduceResourceType.ProduceItem, id)).ToList(),
            ProduceResourceType.ProduceItem => Items(run, setId, count),
            ProduceResourceType.ProduceCustomizeItem => CustomizeItems.Bases(run),
            _ => Cards(run, tokens, count),
        };
    }

    public static string SetId(string effectId)
    {
        var start = effectId.IndexOf("p_rd-", StringComparison.Ordinal);
        if (start < 0)
        {
            return effectId;
        }
        var body = effectId[start..];
        var search = body.IndexOf("-p_card_search-", StringComparison.Ordinal);
        if (search > 0)
        {
            return body[..search];
        }
        foreach (var suffix in new[] { "-select-", "-random-", "-all-" })
        {
            var at = body.LastIndexOf(suffix, StringComparison.Ordinal);
            if (at > 0)
            {
                return body[..at];
            }
        }
        return body;
    }

    private static List<UserProduceProgressEffect.Types.Reward> Drinks(ProduceRun run, HashSet<string> tokens, int count, IEnumerable<string>? extra = null)
    {
        var plan = PlanType(run);
        var rarity = tokens.Contains("ssr") ? ProduceDrinkRarity.Ssr : tokens.Contains("sr") ? ProduceDrinkRarity.Sr : tokens.Contains("r") ? ProduceDrinkRarity.R : ProduceDrinkRarity.Unknown;
        var pool = run.Master.All<Master.ProduceDrink>()
            .Where(d => !d.LibraryHidden && d.OriginSupportCardId.Length == 0 && (d.PlanType == ProducePlanType.Common || d.PlanType == plan))
            .Where(d => d.UnlockProducerLevel <= run.Progress.ProducerLevel)
            .Where(d => rarity == ProduceDrinkRarity.Unknown || d.Rarity == rarity)
            .Select(d => d.Id)
            .Union(extra ?? [])
            .ToList();
        return Sample(run, pool, count).Select(id => Reward(ProduceResourceType.ProduceDrink, id)).ToList();
    }

    private static List<UserProduceProgressEffect.Types.Reward> Items(ProduceRun run, string setId, int count)
    {
        if (setId.Contains("produce_008-end_mid", StringComparison.Ordinal))
        {
            var style = run.Master.Find<Master.IdolCard>(run.Progress.IdolCardId)?.ExamEffectType ?? ProduceExamEffectType.Unknown;
            return FinalItems.TryGetValue(style, out var item) ? [Reward(ProduceResourceType.ProduceItem, item)] : [];
        }
        var plan = PlanType(run);
        var pool = (ItemSets.FirstOrDefault(s => setId.Contains(s.Token, StringComparison.Ordinal)).Ids ?? [])
            .Where(id => run.Master.Find<Master.ProduceItem>(id) is { } item && (item.PlanType == ProducePlanType.Common || item.PlanType == plan))
            .ToList();
        return Sample(run, pool, count).Select(id => Reward(ProduceResourceType.ProduceItem, id)).ToList();
    }

    private static List<UserProduceProgressEffect.Types.Reward> Cards(ProduceRun run, HashSet<string> tokens, int count)
    {
        var plan = PlanType(run);
        var upgrade = tokens.Contains("upgrade_1") ? 1 : 0;
        var category = tokens.Contains("active_skill") ? ProduceCardCategory.ActiveSkill : tokens.Contains("mental_skill") ? ProduceCardCategory.MentalSkill : ProduceCardCategory.Unknown;
        var examGroup = tokens.FirstOrDefault(t => t.StartsWith("exam_", StringComparison.Ordinal) && t != "exam_effect_type");
        if (tokens.Contains("lottery_by_exam_effect_type"))
        {
            examGroup = ExamEffectGroup(run);
        }
        var fixedRarity = tokens.Contains("ssr") ? ProduceCardRarity.Ssr : tokens.Contains("sr") ? ProduceCardRarity.Sr : tokens.Contains("r") ? ProduceCardRarity.R : ProduceCardRarity.Unknown;
        var owned = run.ActiveDeck().Select(c => c.ProduceCardId).ToHashSet(StringComparer.Ordinal);
        var conversions = run.Transaction.All<UserProduceCardConversion>().Where(c => c.Enable).ToDictionary(c => c.BeforeProduceCardId, c => c.AfterProduceCardId, StringComparer.Ordinal);
        var cards = run.Master.All<Master.ProduceCard>()
            .Where(c => c.UpgradeCount == upgrade && !c.LibraryHidden && !c.IsLimited && !c.IsConversion && !c.IsRestrict)
            .Where(c => c.Rarity is ProduceCardRarity.R or ProduceCardRarity.Sr or ProduceCardRarity.Ssr)
            .Where(c => c.Category is ProduceCardCategory.ActiveSkill or ProduceCardCategory.MentalSkill)
            .Where(c => c.OriginIdolCardId.Length == 0 && c.OriginSupportCardId.Length == 0 && c.OriginCharacterId.Length == 0 && c.OriginPrimaStellaIdolCardId.Length == 0)
            .Where(c => c.PlanType == ProducePlanType.Common || c.PlanType == plan)
            .Where(c => run.Progress.ProduceId == "produce-006" || c.UnlockProducerLevel <= run.Progress.ProducerLevel)
            .Where(c => category == ProduceCardCategory.Unknown || (run.Master.Find<Master.ProduceCard>(conversions.GetValueOrDefault(c.Id, c.Id), upgrade) ?? c).Category == category)
            .Where(c => !run.Progress.ExcludeProduceCardIds.Contains(c.Id) && !run.Progress.ExcludeProduceCardIds.Contains(conversions.GetValueOrDefault(c.Id, c.Id)))
            .Where(c => !c.NoDeckDuplication || (!owned.Contains(c.Id) && !owned.Contains(conversions.GetValueOrDefault(c.Id, c.Id))))
            .Where(c => examGroup is null || SuitsStyle(c, examGroup))
            .ToList();
        var picked = new List<UserProduceProgressEffect.Types.Reward>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < count; i++)
        {
            var rarity = fixedRarity != ProduceCardRarity.Unknown ? fixedRarity : RollRarity(run, tokens);
            var candidates = cards.Where(c => c.Rarity == rarity && !used.Contains(c.Id)).ToList();
            if (candidates.Count == 0)
            {
                candidates = cards.Where(c => !used.Contains(c.Id)).ToList();
            }
            if (candidates.Count == 0)
            {
                break;
            }
            var card = candidates[run.Random.Next(candidates.Count)];
            used.Add(card.Id);
            var id = conversions.GetValueOrDefault(card.Id, card.Id);
            var reward = Reward(ProduceResourceType.ProduceCard, id);
            reward.ResourceLevel = upgrade;
            picked.Add(reward);
        }
        return picked;
    }

    private static bool SuitsStyle(Master.ProduceCard card, string style)
    {
        bool Has(params string[] effects) => card.EffectGroupIds.Any(g => effects.Any(e => g.Contains($"-{e}-", StringComparison.Ordinal)));
        if (Has(style))
        {
            return true;
        }
        if (card.PlanType == ProducePlanType.Common)
        {
            return false;
        }
        return style switch
        {
            "exam_card_play_aggressive" => Has("exam_block", "exam_lesson_depend_block") && !Has("exam_review", "exam_lesson_depend_exam_review"),
            "exam_review" => Has("exam_lesson_depend_exam_review"),
            "exam_concentration" => !Has("exam_full_power"),
            "exam_full_power" => !Has("exam_concentration"),
            "exam_parameter_buff" => Has("exam_parameter_buff_multiple_per_turn") || !Has("exam_lesson_buff"),
            "exam_lesson_buff" => !Has("exam_parameter_buff", "exam_parameter_buff_multiple_per_turn"),
            _ => false,
        };
    }

    public static List<UserProduceProgressEffect.Types.Reward> RandomDrinks(ProduceRun run, int count, IEnumerable<string>? extra = null)
    {
        return Drinks(run, [], count, extra);
    }

    public static List<UserProduceProgressEffect.Types.Reward> RandomCards(ProduceRun run, int count, int period, int upgradePermil)
    {
        var tokens = new HashSet<string>(StringComparer.Ordinal) { period switch { 1 => "before_1st", 2 => "before_2nd", _ => "before_3rd" } };
        var cards = Cards(run, tokens, count);
        foreach (var card in cards)
        {
            if (run.Chance(upgradePermil) && run.Master.Find<Master.ProduceCard>(card.ResourceId, 1) is not null)
            {
                card.ResourceLevel = 1;
            }
        }
        return cards;
    }

    private static ProduceCardRarity RollRarity(ProduceRun run, HashSet<string> tokens)
    {
        var (r, sr) = tokens.Contains("before_3rd") || tokens.Contains("late") ? (150, 500)
            : tokens.Contains("before_2nd") ? (300, 500)
            : (450, 450);
        var roll = run.Random.Next(1000);
        return roll < r ? ProduceCardRarity.R : roll < r + sr ? ProduceCardRarity.Sr : ProduceCardRarity.Ssr;
    }

    public static ProducePlanType PlanType(ProduceRun run)
    {
        return run.Master.Find<Master.IdolCard>(run.Progress.IdolCardId)?.PlanType ?? ProducePlanType.Common;
    }

    public static string? ExamEffectGroup(ProduceRun run)
    {
        var type = run.Master.Find<Master.IdolCard>(run.Progress.IdolCardId)?.ExamEffectType ?? ProduceExamEffectType.Unknown;
        return type == ProduceExamEffectType.Unknown ? null : SnakeCase(type.ToString());
    }

    public static string SnakeCase(string name)
    {
        var builder = new System.Text.StringBuilder();
        foreach (var ch in name)
        {
            if (char.IsUpper(ch) && builder.Length > 0)
            {
                builder.Append('_');
            }
            builder.Append(char.ToLowerInvariant(ch));
        }
        return builder.ToString();
    }

    private static List<string> Sample(ProduceRun run, List<string> pool, int count)
    {
        return pool.OrderBy(_ => run.Random.Next()).Take(count).ToList();
    }

    private static UserProduceProgressEffect.Types.Reward Reward(ProduceResourceType type, string id) => new()
    {
        ResourceType = type,
        ResourceId = id,
        Quantity = 1,
    };
}
