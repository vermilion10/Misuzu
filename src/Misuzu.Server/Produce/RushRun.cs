using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.Daily;
using Misuzu.Server.State;
using Definition = Campus.Common.Proto.Client.Api.ProduceTopResponse.Types.ProduceHighScore;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public static class RushRun
{
    public const string ItemSetToken = "rush_item";

    private const string RecordedItemEffect = "p_effect-produce_reward_set-p_rd-event-rush_item-exam_card_play_aggressive-exam_full_power-select-01_01";
    private const string DefinitionTable = "ScoreRushRun";
    private const int CardUpgradePermil = 600;
    private const int LessonGold = 30;
    private const int FirstMidAuditionGold = 110;
    private const int SecondMidAuditionGold = 150;
    private const int FinalAuditionGold = 190;

    public static bool Is(ProduceRun run) => run.Progress.ProduceHighScoreId.Length > 0;

    public static void Clear(UserTransaction tx) => tx.DeleteLocal(DefinitionTable, "current");

    public static void Begin(UserTransaction tx, MasterStore master, UserProduceProgress progress, string eventId, Definition definition)
    {
        progress.ProduceHighScoreId = eventId;
        tx.PutLocal(DefinitionTable, definition, "current");
        AddItems(master, progress, definition);
    }

    public static void RestoreItems(ProduceRun run)
    {
        if (Current(run) is { } definition)
        {
            AddItems(run.Master, run.Progress, definition);
        }
    }

    private static void AddItems(MasterStore master, UserProduceProgress progress, Definition definition)
    {
        var idol = master.Get<Master.IdolCard>(progress.IdolCardId);
        var style = RewardPools.SnakeCase(idol.ExamEffectType.ToString());
        var replaced = definition.OverrideProduceItemIds.FirstOrDefault(o => o.ProduceId == progress.ProduceId);
        foreach (var itemId in (replaced?.ProduceItemIds ?? definition.ProduceItemIds).Select(id => RushStyles.StyleItem(master, id, style)))
        {
            if (master.Find<Master.ProduceItem>(itemId) is { } item && (item.PlanType == ProducePlanType.Common || item.PlanType == idol.PlanType) && progress.ProduceItems.All(i => i.ProduceItemId != itemId))
            {
                progress.ProduceItems.Add(new UserProduceProgress.Types.ProduceItem { ProduceItemId = itemId });
            }
        }
    }

    public static bool OffersCards(ProduceRun run)
    {
        return Is(run) && run.Progress.StepType is ProduceStepType.Present or ProduceStepType.FanPresent && CardPool(run).Count > 0;
    }

    public static List<UserProduceProgressEffect.Types.Reward> Cards(ProduceRun run, int count, IReadOnlySet<string>? replaced = null)
    {
        var pool = CardPool(run);
        if (replaced is not null && pool.Count <= count)
        {
            pool.RemoveAll(replaced.Contains);
        }
        return pool.OrderBy(_ => run.Random.Next()).Take(count).Select(id => new UserProduceProgressEffect.Types.Reward
        {
            ResourceType = ProduceResourceType.ProduceCard,
            ResourceId = id,
            ResourceLevel = run.Chance(CardUpgradePermil) && run.Master.Find<Master.ProduceCard>(id, 1) is not null ? 1 : 0,
            Quantity = 1,
        }).ToList();
    }

    public static string? ShopCard(ProduceRun run)
    {
        var pool = CardPool(run);
        return pool.Count == 0 ? null : pool[run.Random.Next(pool.Count)];
    }

    public static string? ShopDrink(ProduceRun run)
    {
        var pool = Drinks(run);
        return pool.Count == 0 ? null : pool[run.Random.Next(pool.Count)];
    }

    public static IReadOnlyList<string> Drinks(ProduceRun run)
    {
        var plan = RewardPools.PlanType(run);
        return (Rewards(run)?.ProduceDrinkIds ?? []).Select(id => RushStyles.UsableDrink(run.Master, id, plan)).Distinct().ToList();
    }

    public static List<string> Items(ProduceRun run)
    {
        var plan = RewardPools.PlanType(run);
        var owned = run.Progress.ProduceItems.Select(i => i.ProduceItemId).ToHashSet(StringComparer.Ordinal);
        var own = run.Master.Find<Master.IdolCard>(run.Progress.IdolCardId)?.BeforeProduceItemId;
        var type = EffectType(run);
        return (Current(run)?.OverrideExternalProduceRewards.FirstOrDefault(r => r.ExamEffectType == type && r.ProduceId == run.Progress.ProduceId)?.ProduceItemIds ?? [])
            .Where(id => !owned.Contains(id) && id != own && run.Master.Find<Master.ProduceItem>(id) is { } item && (item.PlanType == ProducePlanType.Common || item.PlanType == plan))
            .ToList();
    }

    public static string? ItemEffect(ProduceRun run)
    {
        if (!Is(run) || run.Progress.Status != ProduceProgressStatus.AfterStepAuditionCharacterEvent || run.Progress.StepType != ProduceStepType.AuditionMid1 || Items(run).Count == 0)
        {
            return null;
        }
        const string prefix = "p_effect-produce_reward_set-p_rd-event-rush_item-";
        var style = RewardPools.ExamEffectGroup(run) ?? "";
        if (RecordedItemEffect.Contains(style, StringComparison.Ordinal) && run.Master.Find<Master.ProduceEffect>(RecordedItemEffect) is not null)
        {
            return RecordedItemEffect;
        }
        return run.Master.All<Master.ProduceEffect>().Select(e => e.Id).Where(id => id.StartsWith($"{prefix}{style}-", StringComparison.Ordinal)).Order(StringComparer.Ordinal).FirstOrDefault();
    }

    public static ProduceRewardResult? FinishLesson(ProduceRun run) => Reward(run, LessonGold);

    public static ProduceRewardResult? FinishAudition(ProduceRun run, ProduceStepType type) => Reward(run, type switch
    {
        ProduceStepType.AuditionMid1 => FirstMidAuditionGold,
        ProduceStepType.AuditionMid2 => SecondMidAuditionGold,
        _ => FinalAuditionGold,
    });

    private static ProduceRewardResult? Reward(ProduceRun run, int gold)
    {
        if (!Is(run))
        {
            return null;
        }
        run.Progress.HighScoreGold += gold;
        return new ProduceRewardResult { ResourceType = ProduceResourceType.HighScoreGold, Quantity = gold };
    }

    private static List<string> CardPool(ProduceRun run)
    {
        var owned = run.ActiveDeck().Select(c => c.ProduceCardId).ToHashSet(StringComparer.Ordinal);
        return (Rewards(run)?.ProduceCardIds ?? [])
            .Where(id => !owned.Contains(id) && !run.Progress.ExcludeProduceCardIds.Contains(id) && run.Master.Find<Master.ProduceCard>(id, 0) is not null)
            .ToList();
    }

    private static Campus.Common.Proto.Client.Api.Common.ProduceHighScoreRushExternalProduceReward? Rewards(ProduceRun run)
    {
        var type = EffectType(run);
        return Current(run)?.ExternalProduceRewards.FirstOrDefault(r => r.ExamEffectType == type);
    }

    private static Definition? Current(ProduceRun run)
    {
        return Is(run) ? run.Transaction.FindLocal<Definition>(DefinitionTable, "current") : null;
    }

    private static ProduceExamEffectType EffectType(ProduceRun run)
    {
        return run.Master.Find<Master.IdolCard>(run.Progress.IdolCardId)?.ExamEffectType ?? ProduceExamEffectType.Unknown;
    }
}
